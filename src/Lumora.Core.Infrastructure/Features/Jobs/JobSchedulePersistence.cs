using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations
{
    public sealed class JobScheduleConfiguration : IEntityTypeConfiguration<JobScheduleEntity>
    {
        public void Configure(EntityTypeBuilder<JobScheduleEntity> builder)
        {
            builder.ToTable("JobSchedules");
            builder.HasKey(schedule => schedule.Id);
            builder.Property(schedule => schedule.Id).ValueGeneratedNever();
            builder.Property(schedule => schedule.JobKey).HasMaxLength(JobScheduleEntity.MaxJobKeyLength).IsRequired();
            builder.Property(schedule => schedule.Cron).HasMaxLength(JobScheduleEntity.MaxCronLength).IsRequired();
            builder.Property(schedule => schedule.LeaseOwner).HasMaxLength(JobScheduleEntity.MaxLeaseOwnerLength);
            builder.Property(schedule => schedule.LastRunStatus).HasConversion<string>().HasMaxLength(16);
            builder.HasIndex(schedule => schedule.JobKey).IsUnique();
        }
    }

    public sealed class JobRunConfiguration : IEntityTypeConfiguration<JobRunEntity>
    {
        public void Configure(EntityTypeBuilder<JobRunEntity> builder)
        {
            builder.ToTable("JobRuns");
            builder.HasKey(run => run.Id);
            builder.Property(run => run.Id).ValueGeneratedNever();
            builder.Property(run => run.JobKey).HasMaxLength(JobScheduleEntity.MaxJobKeyLength).IsRequired();
            builder.Property(run => run.Trigger).HasConversion<string>().HasMaxLength(16).IsRequired();
            builder.Property(run => run.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            builder.Property(run => run.Output).HasMaxLength(JobRunEntity.MaxOutputLength);
            builder.Property(run => run.OutputKind).HasMaxLength(JobRunEntity.MaxOutputKindLength);
            builder.Property(run => run.ErrorType).HasMaxLength(JobRunEntity.MaxErrorTypeLength);
            builder.Property(run => run.LeaseOwner).HasMaxLength(JobScheduleEntity.MaxLeaseOwnerLength);
            builder.HasIndex(run => run.StartedAt);
            builder.HasIndex(run => new { run.JobKey, run.StartedAt });
            builder.HasIndex(run => new { run.JobKey, run.Status });
        }
    }

    public sealed class JobScheduleChangeConfiguration : IEntityTypeConfiguration<JobScheduleChangeEntity>
    {
        public void Configure(EntityTypeBuilder<JobScheduleChangeEntity> builder)
        {
            builder.ToTable("JobScheduleChanges");
            builder.HasKey(change => change.Id);
            builder.Property(change => change.Id).ValueGeneratedNever();
            builder.Property(change => change.JobKey).HasMaxLength(JobScheduleEntity.MaxJobKeyLength);
            builder.Property(change => change.Kind).HasConversion<string>().HasMaxLength(24).IsRequired();
            builder.Property(change => change.Before).HasMaxLength(JobScheduleChangeEntity.MaxValueLength);
            builder.Property(change => change.After).HasMaxLength(JobScheduleChangeEntity.MaxValueLength);
            builder.HasIndex(change => change.ChangedAt);
            builder.HasIndex(change => new { change.JobKey, change.ChangedAt });
        }
    }

    public sealed class JobSettingsConfiguration : IEntityTypeConfiguration<JobSettingsEntity>
    {
        public void Configure(EntityTypeBuilder<JobSettingsEntity> builder)
        {
            builder.ToTable("JobSettings");
            builder.HasKey(settings => settings.Id);
            builder.Property(settings => settings.Id).ValueGeneratedNever();
            builder.Property(settings => settings.TimeZone).HasMaxLength(JobSettingsEntity.MaxTimeZoneLength).IsRequired();
        }
    }
}

namespace Lumora.Core.Infrastructure.Repositories
{
    public sealed class JobScheduleRepository(CoreDbContext context) : IJobScheduleRepository
    {
        private DbSet<JobScheduleEntity> Schedules => context.Set<JobScheduleEntity>();
        private DbSet<JobRunEntity> Runs => context.Set<JobRunEntity>();
        private DbSet<JobScheduleChangeEntity> Changes => context.Set<JobScheduleChangeEntity>();
        private DbSet<JobSettingsEntity> Settings => context.Set<JobSettingsEntity>();

        public async Task<IReadOnlyList<JobScheduleEntity>> ListSchedulesAsync(bool forUpdate, CancellationToken cancellationToken) =>
            await (forUpdate ? Schedules.AsTracking() : Schedules.AsNoTracking()).ToListAsync(cancellationToken);

        public Task<JobScheduleEntity?> GetScheduleAsync(string jobKey, CancellationToken cancellationToken) =>
            Schedules.AsTracking().SingleOrDefaultAsync(schedule => schedule.JobKey == jobKey, cancellationToken);

        public async Task AddScheduleAsync(JobScheduleEntity schedule, CancellationToken cancellationToken) =>
            await Schedules.AddAsync(schedule, cancellationToken);

        public async Task<JobScheduleEntity?> ClaimDueAsync(IReadOnlyCollection<string> jobKeys, string owner, DateTime now,
            DateTime leaseUntil, CancellationToken cancellationToken)
        {
            var keys = jobKeys.ToList();
            var candidate = await Schedules.AsNoTracking()
                .Where(schedule => keys.Contains(schedule.JobKey) && !schedule.IsRemoved &&
                    (schedule.RunNowRequestedAt != null || schedule.IsEnabled && schedule.NextRunAt <= now) &&
                    (schedule.LeaseExpiresAt == null || schedule.LeaseExpiresAt < now))
                // Run now first, then the job waiting longest.
                .OrderBy(schedule => schedule.RunNowRequestedAt == null).ThenBy(schedule => schedule.NextRunAt)
                .Select(schedule => new { schedule.Id, schedule.LeaseOwner, schedule.LeaseExpiresAt })
                .FirstOrDefaultAsync(cancellationToken);
            if (candidate is null) return null;
            if (context.Database.IsRelational())
            {
                // Conditional on the lease that was read, so two instances never take the same job.
                var claimed = await Schedules
                    .Where(schedule => schedule.Id == candidate.Id && schedule.LeaseOwner == candidate.LeaseOwner &&
                        schedule.LeaseExpiresAt == candidate.LeaseExpiresAt)
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(schedule => schedule.LeaseOwner, owner)
                        .SetProperty(schedule => schedule.LeaseExpiresAt, leaseUntil), cancellationToken);
                if (claimed == 0) return null;
                var tracked = await Schedules.AsTracking().SingleAsync(schedule => schedule.Id == candidate.Id, cancellationToken);
                await context.Entry(tracked).ReloadAsync(cancellationToken);
                return tracked;
            }
            var entity = await Schedules.AsTracking().SingleAsync(schedule => schedule.Id == candidate.Id, cancellationToken);
            (entity.LeaseOwner, entity.LeaseExpiresAt) = (owner, leaseUntil);
            await context.SaveChangesAsync(cancellationToken);
            return entity;
        }

        public async Task<bool> RenewLeaseAsync(Guid scheduleId, string owner, DateTime leaseUntil, CancellationToken cancellationToken)
        {
            if (context.Database.IsRelational())
                return await Schedules.Where(schedule => schedule.Id == scheduleId && schedule.LeaseOwner == owner)
                    .ExecuteUpdateAsync(update => update.SetProperty(schedule => schedule.LeaseExpiresAt, leaseUntil), cancellationToken) > 0;
            var entity = await Schedules.AsTracking().SingleOrDefaultAsync(schedule => schedule.Id == scheduleId, cancellationToken);
            if (entity?.LeaseOwner != owner) return false;
            entity.LeaseExpiresAt = leaseUntil;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        public Task<JobRunEntity?> GetRunAsync(Guid runId, CancellationToken cancellationToken) =>
            Runs.AsTracking().SingleOrDefaultAsync(run => run.Id == runId, cancellationToken);

        public async Task<IReadOnlyList<JobRunEntity>> ListRunsByIdAsync(IEnumerable<Guid> runIds, CancellationToken cancellationToken)
        {
            var ids = runIds.Distinct().ToList();
            return ids.Count == 0 ? [] : await Runs.AsNoTracking().Where(run => ids.Contains(run.Id)).ToListAsync(cancellationToken);
        }

        public async Task AddRunAsync(JobRunEntity run, CancellationToken cancellationToken) => await Runs.AddAsync(run, cancellationToken);

        public async Task<int> InterruptRunningAsync(string jobKey, Guid except, DateTime now, CancellationToken cancellationToken)
        {
            if (context.Database.IsRelational())
                return await Runs.Where(run => run.JobKey == jobKey && run.Status == JobRunStatus.Running && run.Id != except)
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(run => run.Status, JobRunStatus.Interrupted)
                        .SetProperty(run => run.FinishedAt, now), cancellationToken);
            var stale = await Runs.AsTracking()
                .Where(run => run.JobKey == jobKey && run.Status == JobRunStatus.Running && run.Id != except).ToListAsync(cancellationToken);
            foreach (var run in stale) (run.Status, run.FinishedAt) = (JobRunStatus.Interrupted, now);
            return stale.Count;
        }

        public async Task<IReadOnlyList<JobRunEntity>> RecentRunsAsync(string jobKey, int count, CancellationToken cancellationToken) =>
            await Runs.AsNoTracking().Where(run => run.JobKey == jobKey)
                .OrderByDescending(run => run.StartedAt).ThenByDescending(run => run.Id).Take(count).ToListAsync(cancellationToken);

        public async Task<(IReadOnlyList<JobRunEntity> Items, int Total)> ListRunsAsync(JobRunFilter filter, int skip, int take,
            CancellationToken cancellationToken)
        {
            var query = Filtered(filter);
            var total = await query.CountAsync(cancellationToken);
            var items = await query.OrderByDescending(run => run.StartedAt).ThenByDescending(run => run.Id)
                .Skip(skip).Take(take).ToListAsync(cancellationToken);
            return (items, total);
        }

        public Task<int> CountRunsAsync(JobRunFilter filter, CancellationToken cancellationToken) =>
            Filtered(filter).CountAsync(cancellationToken);

        public async Task<int> DeleteRunsBeforeAsync(DateTime before, CancellationToken cancellationToken)
        {
            var old = Runs.Where(run => run.StartedAt < before && run.Status != JobRunStatus.Running);
            if (context.Database.IsRelational()) return await old.ExecuteDeleteAsync(cancellationToken);
            var items = await old.AsTracking().ToListAsync(cancellationToken);
            Runs.RemoveRange(items);
            await context.SaveChangesAsync(cancellationToken);
            return items.Count;
        }

        public async Task AddChangeAsync(JobScheduleChangeEntity change, CancellationToken cancellationToken) =>
            await Changes.AddAsync(change, cancellationToken);

        public async Task<(IReadOnlyList<JobScheduleChangeEntity> Items, int Total)> ListChangesAsync(JobScheduleChangeFilter filter,
            int skip, int take, CancellationToken cancellationToken)
        {
            var query = Filtered(filter);
            var total = await query.CountAsync(cancellationToken);
            var items = await query.OrderByDescending(change => change.ChangedAt).ThenByDescending(change => change.Id)
                .Skip(skip).Take(take).ToListAsync(cancellationToken);
            return (items, total);
        }

        public Task<int> CountChangesAsync(JobScheduleChangeFilter filter, CancellationToken cancellationToken) =>
            Filtered(filter).CountAsync(cancellationToken);

        public Task<JobSettingsEntity?> GetSettingsAsync(CancellationToken cancellationToken) =>
            Settings.AsTracking().SingleOrDefaultAsync(settings => settings.Id == JobSettingsEntity.SingletonId, cancellationToken);

        public async Task AddSettingsAsync(JobSettingsEntity settings, CancellationToken cancellationToken) =>
            await Settings.AddAsync(settings, cancellationToken);

        public async Task<IReadOnlyDictionary<Guid, JobPerson>> PeopleAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
        {
            var ids = userIds.Distinct().ToList();
            if (ids.Count == 0) return new Dictionary<Guid, JobPerson>();
            return await context.User.AsNoTracking().Where(user => ids.Contains(user.Id))
                .Select(user => new JobPerson(user.Id, user.Email, user.FullName, user.AvatarBlobName))
                .ToDictionaryAsync(person => person.UserId, cancellationToken);
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);

        private IQueryable<JobRunEntity> Filtered(JobRunFilter filter)
        {
            var query = Runs.AsNoTracking();
            if (filter.JobKeys is { } keys)
            {
                var list = keys.ToList();
                query = query.Where(run => list.Contains(run.JobKey));
            }
            if (filter.Status is { } status) query = query.Where(run => run.Status == status);
            if (filter.Overtime is { } overtime) query = query.Where(run => run.IsOvertime == overtime);
            if (filter.Trigger is { } trigger) query = query.Where(run => run.Trigger == trigger);
            if (filter.From is { } from) query = query.Where(run => run.StartedAt >= from);
            if (filter.To is { } to) query = query.Where(run => run.StartedAt < to);
            return query;
        }

        private IQueryable<JobScheduleChangeEntity> Filtered(JobScheduleChangeFilter filter)
        {
            var query = Changes.AsNoTracking();
            if (filter.JobKeys is { } keys)
            {
                var list = keys.ToList();
                query = query.Where(change => change.JobKey != null && list.Contains(change.JobKey));
            }
            if (filter.Kind is { } kind) query = query.Where(change => change.Kind == kind);
            if (filter.From is { } from) query = query.Where(change => change.ChangedAt >= from);
            if (filter.To is { } to) query = query.Where(change => change.ChangedAt < to);
            return query;
        }
    }
}
