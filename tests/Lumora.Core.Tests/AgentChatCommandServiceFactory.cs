using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Tests;

// Builds the chat command service with real repositories, the real run loop and the production
// function set (knowledge.search), so tests exercise the same wiring as the API.
internal static class AgentChatCommandServiceFactory
{
    public static AgentChatCommandService Create(
        CoreTestDbContext db,
        IAgentChatProviderService provider,
        IAgentChatAttachmentService attachments,
        IAiUsagePricing pricing,
        IAgentChatTitleService titles,
        IKnowledgeSearchService? search = null,
        AgentRuntimeOptions? runtimeOptions = null,
        IChatAttachmentStorage? storage = null,
        IProviderFileStagingClient? fileStaging = null,
        IChatGeneratedFileSource? generatedFiles = null,
        IPrivateBlobStorageService? fileStorage = null)
    {
        var options = Options.Create(runtimeOptions ?? new AgentRuntimeOptions());
        var bindings = new AgentProviderBindingRepository(db);
        var registry = new OntologyFunctionRegistry(
            [
                new KnowledgeSearchFunction(bindings, new AgentKnowledgeFileRepository(db), search ?? new NoKnowledgeSearch(), options),
                new FilesAnalyzeFunction(),
                new WebSearchFunction(),
                new ConnectorsCallFunction(),
                new MemoryUpdateFunction(new AgentMemoryRepository(db)),
                new ClarificationRequestFunction(),
                new SessionOutputFunction(),
                new ObjectsQueryFunction(OntologyTestServices.Objects(db)),
                new ActionsProposeFunction(OntologyTestServices.Actions(db))
            ],
            options, NullLogger<OntologyFunctionRegistry>.Instance);
        var staging = new ChatFileStagingService(new AgentChatAttachmentRepository(db), storage ?? new NoStorage(),
            fileStaging ?? new NamedFileStaging(), TestFiles.Repository(db), NullLogger<ChatFileStagingService>.Instance);
        return new AgentChatCommandService(
            new AgentRepository(db), new AgentChatSessionRepository(db), new AgentRunRepository(db),
            new AgentRunLoop(provider, registry, options), registry, new UnitOfWork(db),
            new SendAgentChatMessageCommandValidator(), attachments, pricing, titles, staging,
            OntologyTestServices.Context(db), OntologyTestServices.Actions(db),
            new ChatGeneratedFileService(generatedFiles ?? new GeneratedFiles(), TestFiles.Service(db, fileStorage),
                NullLogger<ChatGeneratedFileService>.Instance),
            NullLogger<AgentChatCommandService>.Instance,
            sessionPreparer: new Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreparer(OntologyTestServices.Objects(db)),
            sessionEvents: new Lumora.Core.Infrastructure.Features.Agents.Repositories.AgentSessionEventRepository(db),
            versions: new Lumora.Core.Infrastructure.Features.Agents.Repositories.AgentVersionRepository(db),
            connectorResolver: Connectors(db),
            memories: new AgentMemoryRepository(db),
            personalPlugins: PersonalPlugins(db));
    }

    // Sign-ins are only read or deleted here, so the sign-in service needs no OAuth client or HTTP.
    public static Lumora.Core.Application.Features.Agents.Plugins.AgentPersonalPluginService PersonalPlugins(CoreTestDbContext db) =>
        new(new AgentConnectorRepository(db), new TenantAgentSettingsRepository(db),
            new Lumora.Core.Application.Features.Agents.Plugins.AgentPluginSignInService(new AgentConnectorRepository(db), null!,
                new TestSecrets(), Options.Create(new Lumora.Core.Application.Features.Agents.Plugins.AgentPluginOptions()),
                NullLogger<Lumora.Core.Application.Features.Agents.Plugins.AgentPluginSignInService>.Instance),
            new AgentRepository(db), new AgentChatSessionRepository(db),
            new Lumora.Core.Infrastructure.Features.Agents.Repositories.AgentVersionRepository(db));

    public static AgentConnectorService Connectors(CoreTestDbContext db, Guid? userId = null,
        Lumora.Core.Application.Features.Agents.Plugins.IMcpOAuthClient? oauth = null,
        Lumora.Core.Application.Features.Agents.Plugins.IAgentPluginSignIn? signIn = null) =>
        new(new AgentConnectorRepository(db), new TestSecrets(), new TestUser(userId), NullLogger<AgentConnectorService>.Instance, oauth, signIn);

    // "p:" marks a protected value; anything else cannot be read back, as after a key ring change.
    public sealed class TestSecrets : Lumora.Core.Application.Features.Ontology.Integrations.IOntologySecretProtector
    {
        public string Protect(string secret) => "p:" + secret;
        public string? Unprotect(string protectedSecret) =>
            protectedSecret.StartsWith("p:", StringComparison.Ordinal) ? protectedSecret[2..] : null;
    }

    private sealed class TestUser(Guid? userId) : Lumora.Core.Application.Interfaces.ICurrentUser
    {
        public Lumora.Identity.Platform.Abstractions.Contracts.CurrentUserDescriptor Current => new(userId is not null, userId?.ToString(), null, null, []);
        public Guid? UserId => userId;
        public Guid? TenantId => null;
        public bool IsAuthenticated => userId is not null;
        public string? Email => null;
        public IReadOnlyCollection<string> Permissions => [];
    }

    // Serves generated files by container and file id; anything else is unavailable.
    public sealed class GeneratedFiles : IChatGeneratedFileSource
    {
        public Dictionary<(string ContainerId, string FileId), byte[]> Files { get; } = [];
        public List<string> Downloads { get; } = [];
        // The files code wrote per container, as ListWrittenAsync returns them.
        public Dictionary<string, List<AgentChatGeneratedFile>> Written { get; } = [];

        public Task<Result<IReadOnlyList<AgentChatGeneratedFile>>> ListWrittenAsync(
            string containerId, int maxFiles, CancellationToken cancellationToken) =>
            Task.FromResult(Written.TryGetValue(containerId, out var files)
                ? Result<IReadOnlyList<AgentChatGeneratedFile>>.Success(files.Take(maxFiles).ToArray())
                : Result<IReadOnlyList<AgentChatGeneratedFile>>.Failure(AgentChatErrors.GeneratedFileUnavailable));

        public Task<Result<byte[]>> DownloadAsync(string containerId, string fileId, long maxBytes, CancellationToken cancellationToken)
        {
            Downloads.Add(fileId);
            return Task.FromResult(Files.TryGetValue((containerId, fileId), out var bytes) && bytes.LongLength <= maxBytes
                ? Result<byte[]>.Success(bytes)
                : Result<byte[]>.Failure(AgentChatErrors.GeneratedFileUnavailable));
        }
    }

    // Stages every file as "provider-<file name>" and records the uploads.
    public sealed class NamedFileStaging : IProviderFileStagingClient
    {
        public List<string> Uploaded { get; } = [];
        public HashSet<string> Failing { get; } = [];

        public Task<Result<string>> UploadAsync(byte[] content, string fileName, CancellationToken cancellationToken)
        {
            if (Failing.Contains(fileName))
                return Task.FromResult(Result<string>.Failure(AgentChatErrors.FileStagingUnavailable));
            Uploaded.Add(fileName);
            return Task.FromResult(Result<string>.Success($"provider-{fileName}"));
        }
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

    private sealed class NoKnowledgeSearch : IKnowledgeSearchService
    {
        public Task<Result<IReadOnlyList<KnowledgeSearchHit>>> SearchAsync(
            string vectorStoreId, string query, int maxResults, CancellationToken cancellationToken) =>
            Task.FromResult(Result<IReadOnlyList<KnowledgeSearchHit>>.Failure(AgentChatErrors.KnowledgeSearchUnavailable));
    }
}
