using Lumora.Core.Infrastructure.Persistence;
using System.Text;
using Lumora.Core.Api.Features.Shared.Services;
using Lumora.Core.Api.Startup;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Messages;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Features.Shared.Messaging;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class LocalMessagingTests
{
    private static readonly byte[] Rules = Encoding.UTF8.GetBytes("Shot blasting needs 100 kg/m2.");

    private sealed class FakeIndexing : IAgentKnowledgeIndexingService
    {
        public List<(string Name, byte[] Bytes)> Uploaded { get; } = [];
        public List<(string VectorStore, string File)> Indexed { get; } = [];
        public int FailuresLeft { get; set; }

        public async Task<string> UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
        {
            // The Foundry upload needs a length and rewinds on retry.
            if (!content.CanSeek) throw new NotSupportedException("The upload stream must be seekable.");
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Uploaded.Add((fileName, buffer.ToArray()));
            return $"provider-{Uploaded.Count}";
        }

        public Task IndexFileAsync(string vectorStoreId, string providerFileId, CancellationToken cancellationToken)
        {
            if (FailuresLeft-- > 0) throw new TimeoutException("synthetic");
            Indexed.Add((vectorStoreId, providerFileId));
            return Task.CompletedTask;
        }
    }

    // Azure Blob's streaming download cannot seek; the memory store's can, so it is wrapped.
    private sealed class ForwardOnlyStorage(OntologyEngineTests.MemoryBlobStorage inner) : IPrivateBlobStorageService
    {
        public Task<BlobUploadResult> UploadAsync(Stream content, string blobName, string contentType, CancellationToken cancellationToken) =>
            inner.UploadAsync(content, blobName, contentType, cancellationToken);

        public async Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken) =>
            new ForwardOnlyStream(await inner.DownloadAsync(containerName, blobName, cancellationToken));

        public Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken) =>
            inner.DeleteIfExistsAsync(blobName, cancellationToken);

        public Task SetTagsAsync(string blobName, IReadOnlyDictionary<string, string> tags, CancellationToken cancellationToken) =>
            inner.SetTagsAsync(blobName, tags, cancellationToken);
    }

    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class Setup : IAsyncDisposable
    {
        private readonly string database = Guid.NewGuid().ToString();
        public CoreTestDbContext Db { get; }
        public OntologyEngineTests.MemoryBlobStorage Storage { get; } = new();
        public FakeIndexing Indexing { get; } = new();
        public ServiceProvider Services { get; }
        public AgentKnowledgeFileEntity Knowledge { get; }
        public IngestionJobEntity Job { get; }

        public Setup()
        {
            Db = InMemoryAppDb.Create(database, ignoreTransactions: true);
            var tenantId = Guid.NewGuid();
            var agent = new AgentEntity { TenantId = tenantId, Name = "Estimator", Status = AgentStatus.Ready };
            var stored = TestFiles.Stored(Db, tenantId, "rules.txt", purpose: FilePurpose.Knowledge, contentType: "text/plain",
                sizeBytes: Rules.Length);
            Knowledge = new AgentKnowledgeFileEntity
            {
                TenantId = tenantId,
                AgentId = agent.Id,
                FileId = stored.Id,
                FileName = "rules.txt",
                ContentType = "text/plain",
                SizeInBytes = Rules.Length,
                Status = KnowledgeFileStatus.QueuedForIngestion
            };
            Job = new IngestionJobEntity { TenantId = tenantId, AgentId = agent.Id, KnowledgeFileId = Knowledge.Id };
            Db.AddRange(agent, Knowledge, Job, new AgentProviderBindingEntity
            {
                TenantId = tenantId,
                AgentId = agent.Id,
                Provider = AgentProviderNames.MicrosoftFoundry,
                ProviderVectorStoreId = "vs-1",
                Status = AgentProviderBindingStatus.Ready,
                IsActive = true
            });
            Db.SaveChanges();
            Storage.Blobs[stored.BlobName] = Rules;

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped(_ => InMemoryAppDb.Create(database, ignoreTransactions: true));
            services.AddScoped<CoreDbContext>(provider => provider.GetRequiredService<CoreTestDbContext>());
            services.AddSingleton<IPrivateBlobStorageService>(new ForwardOnlyStorage(Storage));
            services.AddSingleton<IAgentKnowledgeIndexingService>(Indexing);
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IIngestionJobRepository, IngestionJobRepository>();
            services.AddScoped<IAgentKnowledgeFileRepository, AgentKnowledgeFileRepository>();
            services.AddScoped<IAgentProviderBindingRepository, AgentProviderBindingRepository>();
            services.AddScoped<IFileRepository, FileRepository>();
            services.AddScoped<IAiIngestionJobProcessor, AiIngestionJobProcessor>();
            services.AddScoped<ILocalQueueMessageHandler, LocalAgentFileIngestHandler>();
            services.AddSingleton(new LocalMessageQueue([ServiceBusQueueNames.AiAgentFileIngest]));
            services.AddSingleton<IQueueMessagePublisher, LocalQueueMessagePublisher>();
            services.AddSingleton<LocalQueueWorker>();
            Services = services.BuildServiceProvider();
        }

        public AiAgentFileIngestMessage Message => new()
        {
            JobId = Job.Id,
            TenantId = Job.TenantId,
            AgentId = Job.AgentId,
            KnowledgeFileId = Knowledge.Id,
            BlobContainer = "private",
            BlobName = "rules.txt",
            FileName = Knowledge.FileName
        };

        public async Task<(IngestionJobStatus Job, KnowledgeFileStatus File)> WaitForAsync(
            Func<IngestionJobEntity, bool> done)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                await using var db = InMemoryAppDb.Create(database);
                var job = await db.IngestionJob.AsNoTracking().SingleAsync();
                if (done(job))
                {
                    var file = await db.AgentKnowledgeFile.AsNoTracking().SingleAsync();
                    return (job.Status, file.Status);
                }
                await Task.Delay(50);
            }
            throw new TimeoutException("The local queue did not process the message.");
        }

        public CoreTestDbContext Read() => InMemoryAppDb.Create(database);

        public async ValueTask DisposeAsync() => await Services.DisposeAsync();
    }

    [Fact]
    public async Task Local_transport_indexes_knowledge_with_the_worker_processor()
    {
        await using var setup = new Setup();
        var worker = setup.Services.GetRequiredService<LocalQueueWorker>();
        await worker.StartAsync(default);

        await setup.Services.GetRequiredService<IQueueMessagePublisher>()
            .PublishAsync(ServiceBusQueueNames.AiAgentFileIngest, setup.Message, default);

        var status = await setup.WaitForAsync(job => job.Status == IngestionJobStatus.Succeeded);
        await worker.StopAsync(default);
        Assert.Equal((IngestionJobStatus.Succeeded, KnowledgeFileStatus.Indexed), status);
        var uploaded = Assert.Single(setup.Indexing.Uploaded);
        Assert.Equal("rules.txt", uploaded.Name);
        Assert.Equal(Rules, uploaded.Bytes);
        Assert.Equal([("vs-1", "provider-1")], setup.Indexing.Indexed);
        Assert.Equal("provider-1", (await setup.Read().AgentKnowledgeFile.AsNoTracking().SingleAsync()).ProviderFileId);
    }

    [Fact]
    public async Task A_failed_local_message_is_retried_and_reuses_the_uploaded_provider_file()
    {
        await using var setup = new Setup();
        setup.Indexing.FailuresLeft = 1;
        var worker = setup.Services.GetRequiredService<LocalQueueWorker>();
        await worker.StartAsync(default);

        await setup.Services.GetRequiredService<IQueueMessagePublisher>()
            .PublishAsync(ServiceBusQueueNames.AiAgentFileIngest, setup.Message, default);

        var status = await setup.WaitForAsync(job => job.Status == IngestionJobStatus.Succeeded);
        await worker.StopAsync(default);
        Assert.Equal((IngestionJobStatus.Succeeded, KnowledgeFileStatus.Indexed), status);
        Assert.Single(setup.Indexing.Uploaded);
        Assert.Equal(2, (await setup.Read().IngestionJob.AsNoTracking().SingleAsync()).AttemptCount);
    }

    [Fact]
    public async Task A_message_that_keeps_failing_is_dropped_after_the_last_attempt_and_recorded_as_failed()
    {
        await using var setup = new Setup();
        setup.Indexing.FailuresLeft = int.MaxValue;
        var worker = setup.Services.GetRequiredService<LocalQueueWorker>();
        await worker.StartAsync(default);

        await setup.Services.GetRequiredService<IQueueMessagePublisher>()
            .PublishAsync(ServiceBusQueueNames.AiAgentFileIngest, setup.Message, default);

        var status = await setup.WaitForAsync(job =>
            job.Status == IngestionJobStatus.Failed && job.AttemptCount == LocalQueueWorker.MaxAttempts);
        await Task.Delay(300);
        await worker.StopAsync(default);
        Assert.Equal((IngestionJobStatus.Failed, KnowledgeFileStatus.Failed), status);
        Assert.Equal(LocalQueueWorker.MaxAttempts, (await setup.Read().IngestionJob.AsNoTracking().SingleAsync()).AttemptCount);
    }

    [Fact]
    public async Task Queues_without_a_local_handler_are_dropped_and_never_forwarded()
    {
        var queue = new LocalMessageQueue([ServiceBusQueueNames.AiAgentFileIngest]);
        var publisher = new LocalQueueMessagePublisher(queue, NullLogger<LocalQueueMessagePublisher>.Instance);

        await publisher.PublishAsync(ServiceBusQueueNames.UserInvitations, new { Token = "synthetic" }, default);
        await publisher.PublishAsync(ServiceBusQueueNames.AiAgentFileIngest, new AiAgentFileIngestMessage(), default);

        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var received = new List<string>();
        try
        {
            await foreach (var message in queue.ReadAllAsync(cancel.Token))
                received.Add(message.QueueName);
        }
        catch (OperationCanceledException)
        {
        }
        Assert.Equal([ServiceBusQueueNames.AiAgentFileIngest], received);
    }

    [Theory]
    [InlineData(null, "Development", typeof(ServiceBusMessagePublisher))]
    [InlineData("ServiceBus", "Production", typeof(ServiceBusMessagePublisher))]
    [InlineData("local", "Development", typeof(LocalQueueMessagePublisher))]
    public void The_transport_setting_selects_the_publisher(string? transport, string environment, Type expected)
    {
        var services = Services(transport, environment);
        services.AddSingleton<IPrivateBlobStorageService>(new OntologyEngineTests.MemoryBlobStorage());

        Assert.Equal(expected, services.Single(service => service.ServiceType == typeof(IQueueMessagePublisher))
            .ImplementationType ?? typeof(ServiceBusMessagePublisher));
        Assert.Equal(expected == typeof(LocalQueueMessagePublisher),
            services.Any(service => service.ImplementationType == typeof(LocalQueueWorker)));
    }

    [Theory]
    [InlineData("Local", "Staging")]
    [InlineData("Rabbit", "Development")]
    public void Local_transport_outside_development_or_an_unknown_transport_fails_at_startup(string transport, string environment) =>
        Assert.Throws<InvalidOperationException>(() => Services(transport, environment));

    private static ServiceCollection Services(string? transport, string environment)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ConfigurationKeys.MessagingTransport] = transport
        }).Build();
        var services = new ServiceCollection();
        services.AddQueueMessaging(configuration, new TestEnvironment(environment));
        return services;
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Lumora.Language.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
