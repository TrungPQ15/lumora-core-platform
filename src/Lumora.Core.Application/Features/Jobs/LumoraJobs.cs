using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Application.Features.Jobs;

/// <summary>What a job knows about the run it serves.</summary>
public sealed record JobRunContext(Guid RunId, string JobKey, JobRunTrigger Trigger, DateTime StartedAt);

/// <summary>
/// A short, safe summary of what a run did, shown in History. No private data. <see cref="OutputKind"/> and
/// <see cref="OutputCount"/> let the web word it in the reader's language (<see cref="JobOutputs"/>);
/// <see cref="Output"/> is the English text for exports and for jobs without a kind.
/// </summary>
public sealed record JobRunResult(string? Output, string? OutputKind = null, int? OutputCount = null)
{
    public static JobRunResult Done { get; } = new((string?)null);
}

/// <summary>A background job the job schedule runs. Resolved in its own scope for every run.</summary>
public interface ILumoraJob
{
    Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken);
}

/// <summary>
/// A background job declared in code. <see cref="Key"/> and <see cref="FeatureKey"/> are stable identifiers (schedules
/// and history refer to them); the names are English and the web shows its own translation when it has one.
/// </summary>
/// <param name="DefaultCron">Five-field cron read in the jobs' time zone, used when the job is assigned.</param>
/// <param name="AssignByDefault">Assigned with its default schedule the first time the scheduler sees it.</param>
public sealed record JobDefinition(
    string Key,
    string FeatureKey,
    string FeatureName,
    string Name,
    string Description,
    string DefaultCron,
    int DefaultMaxDurationMinutes = 15,
    bool AssignByDefault = true);

/// <param name="DescriptionValues">The settings the description mentions (for example <c>days</c>), read when the
/// job list is shown, so the web's translated description says what this deployment does.</param>
public sealed record JobRegistration(
    JobDefinition Definition,
    Type JobType,
    Func<IServiceProvider, IReadOnlyDictionary<string, string>>? DescriptionValues = null);

/// <summary>Configuration section <c>Jobs</c>.</summary>
public sealed class JobOptions
{
    public const string SectionName = "Jobs";
    public const int DefaultMaxParallelRuns = 4;
    public const int DefaultHistoryKeepDays = 90;
    /// <summary>Jobs each API instance runs at once (1 to 32).</summary>
    public int MaxParallelRuns { get; set; } = DefaultMaxParallelRuns;
    /// <summary>Days finished job runs are kept before the clean-up job deletes them (7 to 3650).</summary>
    public int HistoryKeepDays { get; set; } = DefaultHistoryKeepDays;

    public int ParallelRuns => Math.Clamp(MaxParallelRuns, 1, 32);
    public int KeepDays => Math.Clamp(HistoryKeepDays, 7, 3650);
}

public static class LumoraJobServiceCollectionExtensions
{
    /// <summary>Declares a background job that platform admins schedule, run now and un-assign on the Job schedule page.</summary>
    /// <param name="descriptionValues">The settings the description mentions, such as <c>("days", 90)</c>.</param>
    public static IServiceCollection AddLumoraJob<TJob>(this IServiceCollection services, JobDefinition definition,
        Func<IServiceProvider, IReadOnlyDictionary<string, string>>? descriptionValues = null)
        where TJob : class, ILumoraJob
    {
        ArgumentNullException.ThrowIfNull(definition);
        services.AddScoped<TJob>();
        services.AddSingleton(new JobRegistration(definition, typeof(TJob), descriptionValues));
        return services;
    }
}

/// <summary>Every job declared with <see cref="LumoraJobServiceCollectionExtensions.AddLumoraJob{TJob}"/>.</summary>
public sealed class JobCatalog
{
    private readonly Dictionary<string, JobRegistration> _byKey;

    private readonly IServiceProvider? _services;

    public JobCatalog(IEnumerable<JobRegistration> registrations, IServiceProvider? services = null)
    {
        _services = services;
        Jobs = registrations.OrderBy(job => job.Definition.FeatureName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(job => job.Definition.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _byKey = new Dictionary<string, JobRegistration>(StringComparer.Ordinal);
        foreach (var job in Jobs)
        {
            var definition = job.Definition;
            if (string.IsNullOrWhiteSpace(definition.Key) || definition.Key.Length > JobScheduleEntity.MaxJobKeyLength)
                throw new InvalidOperationException($"Job key '{definition.Key}' must have 1 to {JobScheduleEntity.MaxJobKeyLength} characters.");
            if (!_byKey.TryAdd(definition.Key, job))
                throw new InvalidOperationException($"Job '{definition.Key}' is declared twice.");
            if (CronSchedule.TryParse(definition.DefaultCron, out var error) is null)
                throw new InvalidOperationException($"Job '{definition.Key}' has an invalid default schedule: {error}");
            if (definition.DefaultMaxDurationMinutes is < JobScheduleEntity.MinMaxDurationMinutes or > JobScheduleEntity.MaxMaxDurationMinutes)
                throw new InvalidOperationException($"Job '{definition.Key}' has a default maximum duration outside 5 to 720 minutes.");
        }
        Keys = _byKey.Keys.ToList();
    }

    public IReadOnlyList<JobRegistration> Jobs { get; }
    public IReadOnlyCollection<string> Keys { get; }

    public JobRegistration? Find(string? key) => key is not null && _byKey.TryGetValue(key, out var job) ? job : null;

    private static readonly IReadOnlyDictionary<string, string> NoValues = new Dictionary<string, string>();

    /// <summary>The settings a job's description mentions (empty when it mentions none).</summary>
    public IReadOnlyDictionary<string, string> DescriptionValues(string key) =>
        Find(key) is { DescriptionValues: { } read } && _services is not null ? read(_services) : NoValues;
}
