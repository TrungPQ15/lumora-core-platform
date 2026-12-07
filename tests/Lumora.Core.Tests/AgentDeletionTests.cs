using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AgentDeletionTests
{
    private static readonly AgentDeletionResources Resources = new(
        ["conv-1"], ["file-1"], ["vs-1"], []);

    [Fact]
    public async Task Delete_archives_cleans_external_resources_then_removes_rows_in_transaction()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.DeleteAsync(fixture.Agent.TenantId, fixture.Agent.Id, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(AgentStatus.Archived, fixture.Agent.Status);
        Assert.False(fixture.Agent.IsPublished);
        Assert.Equal(
        [
            "Save", "DeleteFileAsync:file-1",
            "DeleteVectorStoreAsync:vs-1", "DeleteConversationAsync:conv-1", "BeginTransaction", "DeleteRows", "Commit", "DisposeTransaction"
        ], fixture.Events);
    }

    [Fact]
    public async Task Delete_keeps_rows_and_archived_agent_when_provider_cleanup_fails()
    {
        var fixture = new Fixture(failProviderDeletes: true);

        var result = await fixture.Service.DeleteAsync(fixture.Agent.TenantId, fixture.Agent.Id, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(AgentErrors.DeletionCleanupFailed, result.Error);
        Assert.Equal(AgentStatus.Archived, fixture.Agent.Status);
        Assert.DoesNotContain("DeleteRows", fixture.Events);
        Assert.NotNull(fixture.Agent.DeletionStartedAt);
        Assert.DoesNotContain("BeginTransaction", fixture.Events);
    }

    [Fact]
    public async Task Deletion_resources_include_chat_files_staged_for_analysis()
    {
        using var db = InMemoryAppDb.Create();
        var tenantId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        AgentChatAttachmentEntity Attachment(string blobName, string? providerFileId, Guid? agent = null) => new()
        {
            TenantId = tenantId,
            UserId = Guid.NewGuid(),
            AgentId = agent ?? agentId,
            FileName = "data.csv",
            ContentType = "text/csv",
            File = TestFiles.Stored(db, tenantId, blobName),
            SizeBytes = 4,
            Status = AgentChatAttachmentStatus.Attached,
            UploadExpiresAt = DateTime.UtcNow,
            ProviderFileId = providerFileId
        };
        db.AddRange(
            Attachment("chat/staged", "assistant-staged"),
            Attachment("chat/inline", null),
            Attachment("chat/other-agent", "assistant-other", Guid.NewGuid()),
            new AgentKnowledgeFileEntity
            {
                TenantId = tenantId,
                AgentId = agentId,
                ProviderFileId = "assistant-knowledge",
                FileName = "report.pdf",
                File = TestFiles.Stored(db, tenantId, "knowledge/report", purpose: FilePurpose.Knowledge),
                ContentType = "application/pdf",
                Status = KnowledgeFileStatus.Indexed
            });
        await db.SaveChangesAsync();

        var resources = await new AgentRepository(db).GetDeletionResourcesAsync(agentId, tenantId);

        Assert.Equal(["assistant-knowledge", "assistant-staged"], resources.ProviderFileIds.Order());
        // Every attachment and knowledge entry of the agent has a file; releasing them deletes their bytes.
        Assert.Equal(3, resources.FileIds.Count);
    }

    [Fact]
    public async Task Delete_returns_not_found_for_missing_agent()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.DeleteAsync(fixture.Agent.TenantId, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(AgentErrors.NotFound, result.Error);
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task Delete_does_not_commit_when_concurrent_history_blocks_row_deletion()
    {
        var fixture = new Fixture(deleteRows: false);
        var result = await fixture.Service.DeleteAsync(fixture.Agent.TenantId, fixture.Agent.Id, default);
        Assert.Equal(AgentErrors.RetainedHistory, result.Error);
        Assert.Contains("DeleteRows", fixture.Events);
        Assert.DoesNotContain("Commit", fixture.Events);
        Assert.Contains("DisposeTransaction", fixture.Events);
    }

    [Fact]
    public async Task Delete_with_retained_history_is_blocked_before_external_cleanup_or_archiving()
    {
        var fixture = new Fixture(hasHistory: true);
        var result = await fixture.Service.DeleteAsync(fixture.Agent.TenantId, fixture.Agent.Id, default);
        Assert.Equal(AgentErrors.RetainedHistory, result.Error);
        Assert.Equal(AgentStatus.Published, fixture.Agent.Status);
        Assert.Empty(fixture.Events);
    }

    private sealed class Fixture
    {
        public AgentEntity Agent { get; } = new()
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Status = AgentStatus.Published,
            IsPublished = true
        };

        public List<string> Events { get; } = [];

        public AgentDeletionService Service { get; }

        public Fixture(bool failProviderDeletes = false, bool hasHistory = false, bool deleteRows = true)
        {
            var agents = Stub<IAgentRepository>((method, args) => method.Name switch
            {
                nameof(IAgentRepository.GetByIdForTenantAsync) =>
                    Task.FromResult((Guid)args![0]! == Agent.Id ? Agent : null),
                nameof(IAgentRepository.GetDeletionResourcesAsync) => Task.FromResult(Resources),
                nameof(IAgentRepository.HasRetainedHistoryAsync) => Task.FromResult(hasHistory),
                nameof(IAgentRepository.DeleteWithDependentsAsync) => RecordDelete(deleteRows),
                _ => throw new InvalidOperationException(method.Name)
            });
            var provider = Stub<IAgentProviderResourceCleanupService>((method, args) =>
            {
                Events.Add($"{method.Name}:{args![0]}");
                return Task.FromResult(!failProviderDeletes);
            });
            var unitOfWork = Stub<IUnitOfWork>((method, _) => method.Name switch
            {
                nameof(IUnitOfWork.SaveChangesAsync) => RecordSave(),
                nameof(IUnitOfWork.BeginTransactionAsync) => BeginTransaction(),
                _ => throw new InvalidOperationException(method.Name)
            });
            // The resources in these tests name no files, so releasing is never reached.
            var files = Stub<Lumora.Core.Application.Features.Files.IFileService>((method, _) => throw new InvalidOperationException(method.Name));
            Service = new AgentDeletionService(agents, provider, files, unitOfWork,
                NullLogger<AgentDeletionService>.Instance);
        }

        private Task Record(string value)
        {
            Events.Add(value);
            return Task.CompletedTask;
        }

        private Task<bool> RecordDelete(bool deleted)
        {
            Events.Add("DeleteRows");
            return Task.FromResult(deleted);
        }

        private Task<int> RecordSave()
        {
            Events.Add("Save");
            return Task.FromResult(1);
        }

        private Task<IUnitOfWorkTransaction> BeginTransaction()
        {
            Events.Add("BeginTransaction");
            return Task.FromResult<IUnitOfWorkTransaction>(new Transaction(Events));
        }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, MethodStub>();
        ((MethodStub)(object)stub).Handler = handler;
        return stub;
    }

    public class MethodStub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } =
            (_, _) => throw new InvalidOperationException("No test handler configured.");

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler(targetMethod ?? throw new InvalidOperationException("No method supplied."), args);
    }

    private sealed class Transaction(List<string> events) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            events.Add("Commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            events.Add("DisposeTransaction");
            return ValueTask.CompletedTask;
        }
    }
}
