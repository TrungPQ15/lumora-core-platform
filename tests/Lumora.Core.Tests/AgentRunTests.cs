using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AgentRunTests
{
    [Fact]
    public async Task A_run_is_visible_only_to_the_owner_of_its_session()
    {
        using var fixture = new RunFixture();
        var (session, run) = await fixture.SeedRunAsync();
        var runs = new AgentRunRepository(fixture.Db);

        Assert.NotNull(await runs.GetForOwnerAsync(run.Id, session.Id, fixture.TenantId, fixture.UserId, fixture.AgentId, default));
        Assert.Null(await runs.GetForOwnerAsync(run.Id, session.Id, fixture.TenantId, Guid.NewGuid(), fixture.AgentId, default));
        Assert.Null(await runs.GetForOwnerAsync(run.Id, session.Id, Guid.NewGuid(), fixture.UserId, fixture.AgentId, default));
        Assert.Null(await runs.GetForOwnerAsync(run.Id, session.Id, fixture.TenantId, fixture.UserId, Guid.NewGuid(), default));
        Assert.Null(await runs.GetForOwnerAsync(run.Id, Guid.NewGuid(), fixture.TenantId, fixture.UserId, fixture.AgentId, default));
    }

    [Fact]
    public async Task Runs_for_assistant_messages_include_steps_in_sequence_order()
    {
        using var fixture = new RunFixture();
        var (session, run) = await fixture.SeedRunAsync();
        var runs = new AgentRunRepository(fixture.Db);

        var found = Assert.Single(await runs.ListForAssistantMessagesAsync(
            fixture.TenantId, session.Id, [run.AssistantMessageId!.Value], default));

        Assert.Equal([1, 2], found.Steps.Select(step => step.Sequence));
        Assert.Equal("[S1]", JsonDocument.Parse(found.Citations!.RootElement.GetRawText())
            .RootElement[0].GetProperty("marker").GetString());
        Assert.Empty(await runs.ListForAssistantMessagesAsync(fixture.TenantId, session.Id, [], default));
        Assert.Empty(await runs.ListForAssistantMessagesAsync(Guid.NewGuid(), session.Id, [run.AssistantMessageId!.Value], default));
    }

    [Fact]
    public async Task Deleting_a_thread_hides_its_runs_and_their_steps()
    {
        using var fixture = new RunFixture();
        var (session, run) = await fixture.SeedRunAsync();

        var deleted = await fixture.Sessions.DeleteAsync(fixture.TenantId, fixture.UserId, fixture.AgentId, session.Id, default);

        Assert.True(deleted.IsSuccess);
        var runs = new AgentRunRepository(fixture.Db);
        Assert.Null(await runs.GetForOwnerAsync(run.Id, session.Id, fixture.TenantId, fixture.UserId, fixture.AgentId, default));
        var stored = await fixture.Db.AgentRun.IgnoreQueryFilters().SingleAsync(x => x.Id == run.Id);
        Assert.NotNull(stored.DeletedAt);
        Assert.Empty(await fixture.Db.AgentRunStep.Where(step => step.RunId == run.Id).ToArrayAsync());
    }

    [Fact]
    public async Task Deleting_all_threads_hides_every_run()
    {
        using var fixture = new RunFixture();
        await fixture.SeedRunAsync();
        await fixture.SeedRunAsync();

        var deleted = await fixture.Sessions.DeleteAllAsync(fixture.TenantId, fixture.UserId, fixture.AgentId, default);

        Assert.Equal(2, deleted.Value);
        Assert.Empty(await fixture.Db.AgentRun.ToArrayAsync());
        Assert.Equal(2, await fixture.Db.AgentRun.IgnoreQueryFilters().CountAsync(run => run.DeletedAt != null));
    }

    internal sealed class RunFixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid AgentId { get; } = Guid.NewGuid();
        public Guid ModelId { get; } = Guid.NewGuid();
        public AgentChatSessionService Sessions { get; }

        public RunFixture()
        {
            var sessions = new AgentChatSessionRepository(Db);
            var attachments = new AgentChatAttachmentService(new AgentRepository(Db), sessions,
                new AgentChatAttachmentRepository(Db), new NoStorage(), new RecordingProviderCleanup(), TestFiles.Service(Db),
                TestFiles.Repository(Db), new UnitOfWork(Db), NullLogger<AgentChatAttachmentService>.Instance);
            Sessions = new(sessions, attachments, new NoProviderCleanup(), new UnitOfWork(Db), new NoCleanupSignal(),
                NullLogger<AgentChatSessionService>.Instance);
        }

        public async Task<(AgentChatSessionEntity Session, AgentRunEntity Run)> SeedRunAsync()
        {
            var now = DateTime.UtcNow;
            var session = new AgentChatSessionEntity
            {
                TenantId = TenantId,
                AgentId = AgentId,
                UserId = UserId,
                ProviderAgentName = "test",
                ProviderConversationId = "",
                CreatedAt = now,
                UpdatedAt = now
            };
            var user = new AgentChatMessageEntity
            {
                TenantId = TenantId,
                SessionId = session.Id,
                Role = AgentChatMessageRole.User,
                Content = "hello",
                Sequence = 1,
                CreatedAt = now
            };
            var assistant = new AgentChatMessageEntity
            {
                TenantId = TenantId,
                SessionId = session.Id,
                Role = AgentChatMessageRole.Assistant,
                Content = "Answer [S1]",
                Sequence = 2,
                CreatedAt = now.AddTicks(1)
            };
            session.Messages.AddRange([user, assistant]);
            var run = new AgentRunEntity
            {
                TenantId = TenantId,
                SessionId = session.Id,
                AgentId = AgentId,
                UserId = UserId,
                UserMessageId = user.Id,
                AssistantMessageId = assistant.Id,
                AiModelDeploymentId = ModelId,
                Status = AgentRunStatus.Completed,
                ModelCallCount = 2,
                CorrelationId = "trace",
                Citations = JsonDocument.Parse("""[{"marker":"[S1]","fileName":"report.pdf"}]"""),
                Steps =
                [
                    new() { TenantId = TenantId, Sequence = 2, Kind = AgentRunStepKind.ToolCall, Name = "knowledge.search", InputSummary = "q" },
                    new() { TenantId = TenantId, Sequence = 1, Kind = AgentRunStepKind.Reasoning, Name = "reasoning", InputSummary = "" }
                ]
            };
            session.Runs.Add(run);
            Db.Add(session);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return (session, run);
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class NoStorage : IChatAttachmentStorage
    {
        public string CreateUploadUrl(string blobName, DateTimeOffset expiresAt) => throw new NotSupportedException();
        public Task<ChatBlobProperties?> InspectAsync(string blobName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<byte[]> ReadAsync(string blobName, string etag, long maxBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string blobName, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoProviderCleanup : IAgentProviderResourceCleanupService
    {
        public Task<bool> DeleteConversationAsync(string providerConversationId, CancellationToken cancellationToken) =>
            Task.FromResult(true);
        public Task<bool> DeleteFileAsync(string providerFileId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> DeleteVectorStoreAsync(string vectorStoreId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> RemoveKnowledgeFileAsync(string vectorStoreId, string providerFileId, bool deleteFile, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
