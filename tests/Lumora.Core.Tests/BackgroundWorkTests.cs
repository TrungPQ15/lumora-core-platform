using Lumora.Core.Api.Features.Jobs.Services;
using Lumora.Core.Application.Common.BackgroundWork;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Features.Shared.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Background work runs on messages (owner, 2026-11-25): saved waiting rows announce their queue; nothing polls.</summary>
public sealed class BackgroundWorkTests
{
    private const string Queue = "bike-returns";

    [Fact]
    public async Task Saving_a_waiting_row_announces_its_queue_after_the_save_once_per_queue()
    {
        var signal = new RecordingSignal();
        await using var services = Services(signal, BackgroundWorkServiceCollectionExtensions.When<UserEntity>(Queue,
            user => user.FirstName == "Waiting", user => user.LastName == "Later" ? new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null));
        await using var scope = services.CreateAsyncScope();
        await using var db = InMemoryAppDb.Create(Guid.NewGuid().ToString(), false,
            scope.ServiceProvider.GetRequiredService<BackgroundWorkSaveInterceptor>());

        db.Add(User("Ana", "Rider"));
        await db.SaveChangesAsync();
        Assert.Empty(signal.Calls);

        db.Add(User("Waiting", "Rider"));
        db.Add(User("Waiting", "Rider"));
        await db.SaveChangesAsync();
        var call = Assert.Single(signal.Calls);
        Assert.Equal((Queue, (DateTime?)null), call);

        // Only later work: one scheduled message for the earliest time.
        signal.Calls.Clear();
        var later = User("Ana", "Later");
        db.Add(later);
        await db.SaveChangesAsync();
        later.FirstName = "Waiting";
        await db.SaveChangesAsync();
        Assert.Equal((Queue, (DateTime?)new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc)), Assert.Single(signal.Calls));
    }

    [Fact]
    public async Task A_message_runs_the_work_until_none_is_left_within_its_limit_each_piece_in_its_own_scope()
    {
        var left = 3;
        var scopesSeen = new HashSet<IServiceProvider>();
        var services = new ServiceCollection();
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(Queue, (provider, _) =>
        {
            scopesSeen.Add(provider);
            return Task.FromResult(left-- > 0);
        }, MaxPerMessage: 10));
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration("bike-repairs", (_, _) => Task.FromResult(true), MaxPerMessage: 2));
        await using var provider = services.BuildServiceProvider();
        var runner = new BackgroundWorkRunner(provider.GetServices<BackgroundWorkRegistration>(),
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<BackgroundWorkRunner>.Instance);

        await runner.RunAsync(Queue, default);
        Assert.Equal(-1, left);
        Assert.Equal(4, scopesSeen.Count);
        Assert.True(runner.Handles("bike-repairs"));
        Assert.False(runner.Handles("unknown"));
        // Endless work stops at the limit; the next message (or the resume job) continues it.
        await runner.RunAsync("bike-repairs", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync("unknown", default));
    }

    [Fact]
    public async Task The_signal_publishes_now_or_schedules_later_and_never_throws()
    {
        var publisher = new RecordingPublisher();
        var signal = new BackgroundWorkSignal(publisher, NullLogger<BackgroundWorkSignal>.Instance);
        await signal.AnnounceAsync(Queue, null, default);
        await signal.AnnounceAsync(Queue, DateTime.UtcNow.AddMinutes(10), default);
        Assert.Equal(["publish", "schedule"], publisher.Calls.Select(call => call.Kind));
        Assert.All(publisher.Calls, call => Assert.Equal(Queue, call.Queue));

        publisher.Fail = true;
        await signal.AnnounceAsync(Queue, null, default);
    }

    [Fact]
    public async Task The_resume_job_announces_every_queue_once()
    {
        var signal = new RecordingSignal();
        BackgroundWorkRegistration Work(string queue) => new(queue, (_, _) => Task.FromResult(false));
        var job = new ResumeBackgroundWorkJob([Work(Queue), Work("bike-repairs"), Work(Queue)], signal);
        var result = await job.RunAsync(new JobRunContext(Guid.NewGuid(), BackgroundWorkJobs.ResumeBackgroundWork.Key, JobRunTrigger.Schedule, DateTime.UtcNow), default);
        Assert.Equal("Queues announced: 2", result.Output);
        Assert.Equal([Queue, "bike-repairs"], signal.Calls.Select(call => call.Queue));
        // The Core jobs are valid declarations (cron at least every 5 minutes, durations in range).
        _ = new JobCatalog([.. new ServiceCollection().AddBackgroundWorkJobs()
            .Where(service => service.ServiceType == typeof(JobRegistration))
            .Select(service => (JobRegistration)service.ImplementationInstance!)]);
    }

    [Fact]
    public void The_scheduler_sleeps_until_the_next_job_between_one_second_and_five_minutes()
    {
        var now = new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc);
        Assert.Equal(JobSchedulerWorker.LongestSleep, JobSchedulerWorker.SleepUntil(null, now));
        Assert.Equal(TimeSpan.FromSeconds(1), JobSchedulerWorker.SleepUntil(now.AddMinutes(-3), now));
        Assert.Equal(TimeSpan.FromSeconds(90), JobSchedulerWorker.SleepUntil(now.AddSeconds(90), now));
        Assert.Equal(JobSchedulerWorker.LongestSleep, JobSchedulerWorker.SleepUntil(now.AddHours(6), now));
    }

    private static UserEntity User(string first, string last) =>
        new() { Id = Guid.NewGuid(), Email = $"{Guid.NewGuid():N}@bikerental.example.test", FirstName = first, LastName = last };

    private static ServiceProvider Services(IBackgroundWorkSignal signal, params BackgroundWorkTrigger[] triggers)
    {
        var services = new ServiceCollection();
        services.AddSingleton(signal);
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(Queue, (_, _) => Task.FromResult(false)), triggers);
        services.AddScoped<BackgroundWorkSaveInterceptor>();
        return services.BuildServiceProvider();
    }

    private sealed class RecordingSignal : IBackgroundWorkSignal
    {
        public List<(string Queue, DateTime? NotBefore)> Calls { get; } = [];

        public Task AnnounceAsync(string queue, DateTime? notBefore, CancellationToken cancellationToken)
        {
            Calls.Add((queue, notBefore));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingPublisher : IQueueMessagePublisher
    {
        public List<(string Kind, string Queue)> Calls { get; } = [];
        public bool Fail { get; set; }

        public Task PublishAsync<TMessage>(string queueName, TMessage message, CancellationToken cancellationToken)
        {
            if (Fail) throw new InvalidOperationException("Service Bus is unreachable.");
            Calls.Add(("publish", queueName));
            return Task.CompletedTask;
        }

        public Task ScheduleAsync<TMessage>(string queueName, TMessage message, DateTimeOffset enqueueAt, CancellationToken cancellationToken)
        {
            Calls.Add(("schedule", queueName));
            return Task.CompletedTask;
        }
    }
}
