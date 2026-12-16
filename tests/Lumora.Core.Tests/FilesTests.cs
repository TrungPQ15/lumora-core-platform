using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using System.Text;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Messages;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class FilesTests
{
    private sealed class Setup
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public AgentGroupTests.MemoryAttachmentStorage Storage { get; } = new();
        public RecordingProviderCleanup ProviderCleanup { get; } = new();
        public AgentChatCommandServiceFactory.NamedFileStaging Staging { get; } = new();
        public List<object> Published { get; } = [];
        public Guid UserId { get; } = Guid.NewGuid();
        public AgentEntity Agent { get; }

        public Setup()
        {
            var tenantId = Guid.NewGuid();
            Agent = new AgentEntity
            {
                TenantId = tenantId,
                Name = "Estimator",
                Status = AgentStatus.Ready
            };
            Db.Add(Agent);
            Db.SaveChanges();
            Attachments = new AgentChatAttachmentService(new AgentRepository(Db), new AgentChatSessionRepository(Db),
                new AgentChatAttachmentRepository(Db), Storage, ProviderCleanup, TestFiles.Service(Db, Storage), TestFiles.Repository(Db),
                new UnitOfWork(Db), NullLogger<AgentChatAttachmentService>.Instance);
        }

        public AgentChatAttachmentService Attachments { get; }

        public ChatFileStagingService StagingService() => new(new AgentChatAttachmentRepository(Db), Storage, Staging,
            TestFiles.Repository(Db), NullLogger<ChatFileStagingService>.Instance);

        public AgentKnowledgeFileCommandService Knowledge() => new(
            new AgentRepository(Db),
            Stub<IAgentProviderBindingCommandService>((_, _) => Task.FromResult(Result<AgentProviderBindingResponse>.Success(new(
                Guid.NewGuid(), Agent.Id, AgentProviderNames.MicrosoftFoundry, null, null, null, null, null, null, "vs", "model",
                AgentRuntimeType.Prompt, AgentInteractionMode.Text, AgentProviderBindingStatus.Ready, true)))),
            Stub<ITenantUserRepository>((_, _) => Task.FromResult(true)),
            new AgentKnowledgeFileRepository(Db), new IngestionJobRepository(Db),
            Stub<IQueueMessagePublisher>((_, args) =>
            {
                Published.Add(args![1]!);
                return Task.CompletedTask;
            }),
            new UnitOfWork(Db), new UploadAgentKnowledgeFileCommandValidator(), TestFiles.Service(Db, Storage),
            new AgentChatAttachmentRepository(Db));

        public AgentKnowledgeFileDeletionService Deletion(bool member = true) => new(
            Stub<ITenantUserRepository>((_, _) => Task.FromResult(member)),
            new AgentKnowledgeFileRepository(Db), new AgentProviderBindingRepository(Db), ProviderCleanup,
            TestFiles.Service(Db, Storage), TestFiles.Repository(Db), new UnitOfWork(Db));

        // An indexed knowledge entry: the agent's vector store and the entry's provider file.
        public async Task<AgentKnowledgeFileEntity> IndexedAsync(Guid knowledgeFileId)
        {
            Db.ChangeTracker.Clear();
            if (!await Db.AgentProviderBinding.AnyAsync())
                Db.Add(new AgentProviderBindingEntity
                {
                    TenantId = Agent.TenantId,
                    AgentId = Agent.Id,
                    Provider = AgentProviderNames.MicrosoftFoundry,
                    ProviderVectorStoreId = "vs-1",
                    Status = AgentProviderBindingStatus.Ready,
                    IsActive = true
                });
            var knowledge = await Db.AgentKnowledgeFile.SingleAsync(item => item.Id == knowledgeFileId);
            knowledge.Status = KnowledgeFileStatus.Indexed;
            knowledge.ProviderFileId = $"provider-{knowledge.FileName}";
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return knowledge;
        }

        public RecordingIndexing Indexing { get; } = new();
        // Reads images put in knowledge (2026-12-16).
        public Lumora.AI.Platform.Abstractions.Chat.IAgentChatRuntime? Runtime { get; init; }

        // Runs the ingestion messages published so far through the worker's processor.
        public async Task IngestAsync()
        {
            Db.ChangeTracker.Clear();
            if (!await Db.AgentProviderBinding.AnyAsync())
            {
                Db.Add(new AgentProviderBindingEntity
                {
                    TenantId = Agent.TenantId,
                    AgentId = Agent.Id,
                    Provider = AgentProviderNames.MicrosoftFoundry,
                    ProviderVectorStoreId = "vs-1",
                    ModelDeploymentName = "model-1",
                    Status = AgentProviderBindingStatus.Ready,
                    IsActive = true
                });
                await Db.SaveChangesAsync();
            }
            foreach (var message in Published.OfType<AiAgentFileIngestMessage>().ToArray())
            {
                await new AiIngestionJobProcessor(new IngestionJobRepository(Db), new AgentKnowledgeFileRepository(Db),
                    new AgentProviderBindingRepository(Db), Storage, TestFiles.Repository(Db), Indexing, new UnitOfWork(Db),
                    NullLogger<AiIngestionJobProcessor>.Instance, Runtime).ProcessAsync(message, default);
                Db.ChangeTracker.Clear();
            }
            Published.Clear();
        }

        public async Task<AgentChatAttachmentEntity> VerifiedAsync(string fileName, string contentType, byte[] bytes, Guid? sessionId = null)
        {
            var created = await Attachments.CreateAsync(Agent.TenantId, UserId, Agent.Id, new(fileName, contentType, bytes.Length, sessionId), default);
            Assert.True(created.IsSuccess, created.Error?.Message);
            var entity = await Db.AgentChatAttachment.SingleAsync(item => item.Id == created.Value!.Id);
            Storage.Blobs[entity.File.BlobName] = (bytes, contentType);
            Assert.True((await Attachments.VerifyAsync(Agent.TenantId, UserId, Agent.Id, entity.Id, default)).IsSuccess);
            return entity;
        }
    }

    internal sealed class RecordingIndexing : IAgentKnowledgeIndexingService
    {
        public List<string> Uploaded { get; } = [];
        public List<string> UploadedText { get; } = [];
        public List<(string VectorStore, string File)> Indexed { get; } = [];

        public Task<string> UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
        {
            Uploaded.Add(fileName);
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            UploadedText.Add(Encoding.UTF8.GetString(copy.ToArray()));
            return Task.FromResult($"knowledge-{fileName}");
        }

        public Task IndexFileAsync(string vectorStoreId, string providerFileId, CancellationToken cancellationToken)
        {
            Indexed.Add((vectorStoreId, providerFileId));
            return Task.CompletedTask;
        }
    }

    private static readonly byte[] Notes = Encoding.UTF8.GetBytes("Shot blasting: 100 kg/m2 met the target.");

    [Fact]
    public void Paths_hold_only_identifiers_and_sheets_become_quoted_csv()
    {
        var (tenant, file) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal($"tenants/{tenant}/files/{file}/original", FilePaths.Original(tenant, file));
        Assert.Equal($"tenants/{tenant}/files/{file}/derived/table/projects.csv",
            FilePaths.Derived(tenant, file, FileArtifactKind.Table, "projects.csv"));
        var csv = FileService.Csv(new TabularSheet("x", [["Code", "Name"], ["P-1", "Bridge, \"north\""], ["P-2", null]]));
        Assert.Equal("Code,Name\r\nP-1,\"Bridge, \"\"north\"\"\"\r\nP-2,\r\n", csv);
        var used = new HashSet<string>();
        Assert.Equal(["projects", "projects-2", "sheet", "q1-2026-plan"],
            new[] { "Projects", "projects", "  ", "Q1 / 2026 plan" }.Select(name => FileService.UniqueSlug(name, used)));
    }

    [Fact]
    public async Task A_chat_upload_is_a_file_at_the_tenant_path_with_its_hash_and_derived_sheets()
    {
        var setup = new Setup();

        var attachment = await setup.VerifiedAsync(EstimatesWorkbook.FileName, ChatAttachmentRules.ExcelContentType, EstimatesWorkbook.Create());

        var file = await setup.Db.File.Include(item => item.Artifacts).SingleAsync(item => item.Id == attachment.FileId);
        Assert.Equal(FilePaths.Original(setup.Agent.TenantId, file.Id), attachment.File.BlobName);
        Assert.Equal((FileStatus.Available, FilePurpose.ChatAttachment, FileService.Hash(EstimatesWorkbook.Create())),
            (file.Status, file.Purpose, file.ContentSha256));
        Assert.Equal(["Lines", "Offices", "Projects"], file.Artifacts.Select(item => item.Name).Order());
        var projects = file.Artifacts.Single(item => item.Name == "Projects");
        Assert.StartsWith("Code,Project,Office code", Encoding.UTF8.GetString(setup.Storage.Blobs[projects.BlobName!].Bytes));

        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id, default)).IsSuccess);
        setup.Db.ChangeTracker.Clear();
        Assert.Equal(FileStatus.Deleted, (await setup.Db.File.SingleAsync(item => item.Id == file.Id)).Status);
        Assert.DoesNotContain(setup.Storage.Blobs.Keys, key => key.Contains(file.Id.ToString(), StringComparison.Ordinal));
    }


    [Fact]
    public async Task Stored_blobs_carry_purpose_and_state_index_tags_and_a_refused_tag_never_fails_the_upload()
    {
        var setup = new Setup();
        var workbook = await setup.VerifiedAsync(EstimatesWorkbook.FileName, ChatAttachmentRules.ExcelContentType, EstimatesWorkbook.Create());
        var file = await setup.Db.File.AsNoTracking().Include(item => item.Artifacts).SingleAsync(item => item.Id == workbook.FileId);
        string[] blobs = [file.BlobName, .. file.Artifacts.Select(artifact => artifact.BlobName!)];

        Assert.Equal(4, blobs.Length);
        Assert.All(blobs, blob => Assert.Equal(
            new Dictionary<string, string> { ["purpose"] = "ChatAttachment", ["state"] = "available" }, setup.Storage.Tags[blob]));

        // Released: tagged before the bytes go, so a blob whose deletion failed is marked for a lifecycle rule.
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, workbook.Id, default)).IsSuccess);
        Assert.All(blobs, blob => Assert.Equal("released", setup.Storage.Tags[blob]["state"]));
        Assert.DoesNotContain(setup.Storage.Blobs.Keys, blobs.Contains);

        // A store that refuses tags still stores, verifies and releases the file.
        setup.Storage.RefuseTags = true;
        var notes = await setup.VerifiedAsync("notes.txt", "text/plain", Notes);
        Assert.Equal(FileStatus.Available, (await setup.Db.File.AsNoTracking().SingleAsync(item => item.Id == notes.FileId)).Status);
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, notes.Id, default)).IsSuccess);
        Assert.Equal(FileStatus.Deleted, (await setup.Db.File.AsNoTracking().SingleAsync(item => item.Id == notes.FileId)).Status);
    }

    [Fact]
    public async Task A_workbook_attachment_s_sheets_download_as_csv_for_its_owner_only()
    {
        var setup = new Setup();
        var workbook = await setup.VerifiedAsync(EstimatesWorkbook.FileName, ChatAttachmentRules.ExcelContentType, EstimatesWorkbook.Create());
        var (tenant, agent) = (setup.Agent.TenantId, setup.Agent.Id);

        var tables = await setup.Attachments.ListTablesAsync(tenant, setup.UserId, agent, workbook.Id, default);

        Assert.True(tables.IsSuccess, tables.Error?.Message);
        // Workbook order.
        Assert.Equal(["Offices", "Projects", "Lines"], tables.Value!.Select(table => table.Name));
        var projects = tables.Value![1];
        var csv = await setup.Attachments.DownloadTableAsync(tenant, setup.UserId, agent, workbook.Id, projects.Id, default);
        Assert.True(csv.IsSuccess, csv.Error?.Message);
        Assert.Equal(("estimates_2026 - Projects.csv", "text/csv"), (csv.Value!.FileName, csv.Value.ContentType));
        Assert.StartsWith("Code,Project,Office code", Encoding.UTF8.GetString(csv.Value.Bytes));
        Assert.Equal(projects.SizeBytes, csv.Value.Bytes.LongLength);
        var tableLink = await setup.Attachments.TableLinkAsync(tenant, setup.UserId, agent, workbook.Id, projects.Id, default);
        Assert.True(tableLink.IsSuccess, tableLink.Error?.Message);
        Assert.Equal(("estimates_2026 - Projects.csv", "text/csv"), (tableLink.Value!.FileName, tableLink.Value.ContentType));
        Assert.Contains("sp=r", tableLink.Value.Url);
        var fileLink = await setup.Attachments.LinkAsync(tenant, setup.UserId, agent, workbook.Id, default);
        Assert.Equal((EstimatesWorkbook.FileName, ChatAttachmentRules.ExcelContentType), (fileLink.Value!.FileName, fileLink.Value.ContentType));
        Assert.True(fileLink.Value.ExpiresAt <= DateTimeOffset.UtcNow.Add(ChatAttachmentRules.ReadLinkLifetime));
        Assert.Equal(AgentChatErrors.AttachmentNotFound, (await setup.Attachments.LinkAsync(tenant, Guid.NewGuid(), agent, workbook.Id, default)).Error);
        Assert.Equal(AgentChatErrors.AttachmentNotFound,
            (await setup.Attachments.TableLinkAsync(tenant, Guid.NewGuid(), agent, workbook.Id, projects.Id, default)).Error);

        // Only the owner reads them, only this attachment's tables resolve, and a text file has none.
        Assert.Equal(AgentChatErrors.AttachmentNotFound, (await setup.Attachments.ListTablesAsync(tenant, Guid.NewGuid(), agent, workbook.Id, default)).Error);
        Assert.Equal(AgentChatErrors.AttachmentNotFound,
            (await setup.Attachments.DownloadTableAsync(tenant, Guid.NewGuid(), agent, workbook.Id, projects.Id, default)).Error);
        var notes = await setup.VerifiedAsync("notes.txt", "text/plain", Notes);
        Assert.Empty((await setup.Attachments.ListTablesAsync(tenant, setup.UserId, agent, notes.Id, default)).Value!);
        Assert.Equal(AgentChatErrors.AttachmentNotFound,
            (await setup.Attachments.DownloadTableAsync(tenant, setup.UserId, agent, notes.Id, projects.Id, default)).Error);
        // Gone with the attachment.
        Assert.True((await setup.Attachments.DeleteAsync(tenant, setup.UserId, agent, workbook.Id, default)).IsSuccess);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, (await setup.Attachments.ListTablesAsync(tenant, setup.UserId, agent, workbook.Id, default)).Error);
        Assert.Equal(AgentChatErrors.AttachmentNotFound,
            (await setup.Attachments.TableLinkAsync(tenant, setup.UserId, agent, workbook.Id, projects.Id, default)).Error);
        Assert.Equal("q1_plan - Sheet_ 1_2.csv", AgentChatAttachmentService.TableFileName("q1_plan.xlsx", "Sheet: 1/2"));
    }

    [Fact]
    public async Task The_same_bytes_in_another_thread_reuse_the_staged_provider_file()
    {
        var setup = new Setup();
        var first = await setup.VerifiedAsync("notes-a.txt", "text/plain", Notes);
        var second = await setup.VerifiedAsync("notes-b.txt", "text/plain", Notes);
        var staging = setup.StagingService();

        var firstStaged = await staging.StageAsync(new(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, null,
            [new(first, new(Notes, first.FileName, first.ContentType))]), default);
        await setup.Db.SaveChangesAsync();
        var secondStaged = await staging.StageAsync(new(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, null,
            [new(second, new(Notes, second.FileName, second.ContentType))]), default);
        await setup.Db.SaveChangesAsync();

        Assert.Equal(["notes-a.txt"], setup.Staging.Uploaded);
        Assert.Equal(firstStaged[0].ProviderFileId, secondStaged[0].ProviderFileId);
        // Deleting the first attachment keeps the provider file the second still uses.
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, first.Id, default)).IsSuccess);
        Assert.Empty(setup.ProviderCleanup.DeletedFiles);
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, second.Id, default)).IsSuccess);
        Assert.Equal(["provider-notes-a.txt"], setup.ProviderCleanup.DeletedFiles);
    }

    [Fact]
    public async Task A_chat_attachment_is_promoted_to_knowledge_without_copying_and_outlives_the_chat()
    {
        var setup = new Setup();
        var attachment = await setup.VerifiedAsync("notes.txt", "text/plain", Notes);
        var blobsBefore = setup.Storage.Blobs.Count;

        var promoted = await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id), default);

        Assert.True(promoted.IsSuccess, promoted.Error?.Message);
        Assert.Equal(blobsBefore, setup.Storage.Blobs.Count);
        var knowledge = await setup.Db.AgentKnowledgeFile.SingleAsync();
        Assert.Equal((attachment.FileId, KnowledgeFileStatus.QueuedForIngestion), (knowledge.FileId, knowledge.Status));
        var message = Assert.IsType<AiAgentFileIngestMessage>(Assert.Single(setup.Published));
        Assert.Equal((knowledge.Id, attachment.File.BlobName, FileService.Hash(Notes)), (message.KnowledgeFileId, message.BlobName, message.ChecksumSha256));
        Assert.Equal(AgentKnowledgeFileErrors.AlreadyInKnowledge, (await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id), default)).Error);

        // Deleting the chat attachment keeps the bytes: knowledge still uses the file.
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id, default)).IsSuccess);
        Assert.Contains(attachment.File.BlobName, setup.Storage.Blobs.Keys);
        Assert.Equal(FileStatus.Available, (await setup.Db.File.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Promotion_checks_the_file_type_and_ownership()
    {
        var setup = new Setup();
        // Spreadsheets and images became knowledge types on 2026-12-16; a web page still is not one.
        var workbook = await setup.VerifiedAsync("page.html", "text/html", Encoding.UTF8.GetBytes("<p>Rebar prices</p>"));
        Assert.Equal(AgentKnowledgeFileErrors.UnsupportedKnowledgeType, (await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, workbook.Id), default)).Error);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, (await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, Guid.NewGuid(), setup.Agent.Id, workbook.Id), default)).Error);

    }

    [Fact]
    public async Task Knowledge_uploads_store_a_file_with_a_server_hash()
    {
        var setup = new Setup();
        using var content = new MemoryStream(Notes);

        var uploaded = await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id, setup.UserId, "rules.txt", "text/plain",
            Notes.Length, content, null), default);

        Assert.True(uploaded.IsSuccess, uploaded.Error?.Message);
        var knowledge = await setup.Db.AgentKnowledgeFile.SingleAsync();
        var file = await setup.Db.File.SingleAsync();
        Assert.Equal((file.Id, FileService.Hash(Notes), FilePurpose.Knowledge), (knowledge.FileId, file.ContentSha256, file.Purpose));
        Assert.Equal(Notes, setup.Storage.Blobs[file.BlobName].Bytes);
        using var wrongSize = new MemoryStream(Notes);
        Assert.Equal(AgentKnowledgeFileErrors.InvalidUpload, (await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id,
            setup.UserId, "rules.txt", "text/plain", Notes.Length + 1, wrongSize, null), default)).Error);
    }

    [Fact]
    public async Task Spreadsheets_and_images_in_knowledge_are_indexed_as_text_made_from_them()
    {
        var runtime = new ImageRuntime("Pho bo | 50.000d");
        var setup = new Setup { Runtime = runtime };
        var csv = Encoding.UTF8.GetBytes("Dish,Price\nPho bo,50000\n");
        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13];
        // Safari on iPhone sends no type or a generic one: the extension decides.
        foreach (var (name, type, bytes) in new[]
                 {
                     ("menu.csv", "", csv), ("menu.png", "application/octet-stream", png), ("guide.md", "", Notes),
                     ("prices.xlsx", "application/octet-stream", EstimatesWorkbook.Create())
                 })
        {
            using var content = new MemoryStream(bytes);
            var uploaded = await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id, setup.UserId, name, type,
                bytes.Length, content, null), default);
            Assert.True(uploaded.IsSuccess, uploaded.Error?.Message);
        }
        await setup.IngestAsync();

        Assert.Equal(["menu.csv.txt", "menu.png.txt", "guide.md", "prices.xlsx.txt"], setup.Indexing.Uploaded);
        Assert.Equal("Spreadsheet: menu.csv\n\nSheet: menu\nDish,Price\r\nPho bo,50000\r\n", setup.Indexing.UploadedText[0]);
        Assert.Equal("Image: menu.png\n\nPho bo | 50.000d\n", setup.Indexing.UploadedText[1]);
        Assert.Equal(Encoding.UTF8.GetString(Notes), setup.Indexing.UploadedText[2]);
        Assert.Contains("Sheet: Projects\nCode,Project,Office code", setup.Indexing.UploadedText[3]);
        var request = Assert.Single(runtime.Requests);
        Assert.Equal(("model-1", "image/png", "menu.png"),
            (request.ModelDeploymentName, request.Attachments!.Single().ContentType, request.Attachments!.Single().FileName));
        Assert.Equal(["conversation-1"], runtime.Deleted);
        Assert.All(await setup.Db.AgentKnowledgeFile.ToListAsync(), item => Assert.Equal(KnowledgeFileStatus.Indexed, item.Status));
    }

    private sealed class ImageRuntime(string answer) : Lumora.AI.Platform.Abstractions.Chat.IAgentChatRuntime
    {
        public List<Lumora.AI.Platform.Abstractions.Chat.FoundryChatRequest> Requests { get; } = [];
        public List<string> Deleted { get; } = [];

        public async IAsyncEnumerable<Lumora.AI.Platform.Abstractions.Chat.AiChatStreamEvent> StreamAsync(
            Lumora.AI.Platform.Abstractions.Chat.FoundryChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new(ProviderConversationId: "conversation-1", IsStarted: true);
            yield return new(Text: answer);
            yield return new(IsCompleted: true, InputTokenCount: 900, OutputTokenCount: 20);
        }

        public Task<Lumora.AI.Platform.Abstractions.Results.AiResult> DeleteConversationAsync(
            string providerConversationId, CancellationToken cancellationToken)
        {
            Deleted.Add(providerConversationId);
            return Task.FromResult(Lumora.AI.Platform.Abstractions.Results.AiResult.Success());
        }
    }

    [Fact]
    public async Task Deleting_promoted_knowledge_removes_it_from_the_index_and_keeps_the_chat_file()
    {
        var setup = new Setup();
        var attachment = await setup.VerifiedAsync("notes.txt", "text/plain", Notes);
        var promoted = await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id), default);
        var knowledge = await setup.IndexedAsync(promoted.Value!.KnowledgeFileId);

        var deleted = await setup.Deletion().DeleteAsync(
            new DeleteAgentKnowledgeFileCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, knowledge.Id), default);

        Assert.True(deleted.IsSuccess, deleted.Error?.Message);
        Assert.Equal([("vs-1", "provider-notes.txt")], setup.ProviderCleanup.RemovedKnowledgeFiles);
        setup.Db.ChangeTracker.Clear();
        Assert.Equal(KnowledgeFileStatus.Deleted, (await setup.Db.AgentKnowledgeFile.SingleAsync()).Status);
        // The chat attachment still uses the file, so its bytes stay.
        Assert.Equal(FileStatus.Available, (await setup.Db.File.SingleAsync()).Status);
        Assert.Contains(attachment.File.BlobName, setup.Storage.Blobs.Keys);
        // The list hides it, and the file can be added again.
        var listed = await new AgentKnowledgeFileQueryService(new AgentRepository(setup.Db), new AgentKnowledgeFileRepository(setup.Db))
            .ListAsync(setup.Agent.Id, setup.Agent.TenantId, default);
        Assert.Empty(listed.Value!);
        Assert.True((await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id), default)).IsSuccess);
        Assert.Equal(AgentKnowledgeFileErrors.KnowledgeFileNotFound, (await setup.Deletion().DeleteAsync(
            new DeleteAgentKnowledgeFileCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, knowledge.Id), default)).Error);
    }

    [Fact]
    public async Task Knowledge_reuses_the_provider_file_the_agent_holds_for_the_same_bytes_and_keeps_it_while_used()
    {
        var setup = new Setup();
        var attachment = await setup.VerifiedAsync("notes.txt", "text/plain", Notes);
        await setup.StagingService().StageAsync(new(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, null,
            [new(attachment, new(Notes, attachment.FileName, attachment.ContentType))]), default);
        await setup.Db.SaveChangesAsync();

        // A promoted attachment and an upload of the same bytes both index the provider file staged for chat.
        var promoted = await setup.Knowledge().PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id), default);
        await setup.IngestAsync();
        using var content = new MemoryStream(Notes);
        var uploaded = await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id, setup.UserId, "rules.txt", "text/plain",
            Notes.Length, content, null), default);
        await setup.IngestAsync();

        Assert.Empty(setup.Indexing.Uploaded);
        Assert.Equal([("vs-1", "provider-notes.txt"), ("vs-1", "provider-notes.txt")], setup.Indexing.Indexed);
        Assert.All(await setup.Db.AgentKnowledgeFile.ToListAsync(), item =>
            Assert.Equal((KnowledgeFileStatus.Indexed, "provider-notes.txt"), (item.Status, item.ProviderFileId)));

        // Other bytes are uploaded once, and a chat attachment with them later reuses the knowledge copy.
        var other = Encoding.UTF8.GetBytes("Rebar deliveries arrive on Mondays.");
        using var otherContent = new MemoryStream(other);
        await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id, setup.UserId, "rebar.txt", "text/plain",
            other.Length, otherContent, null), default);
        await setup.IngestAsync();
        var rebar = await setup.VerifiedAsync("rebar-copy.txt", "text/plain", other);
        var staged = await setup.StagingService().StageAsync(new(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, null,
            [new(rebar, new(other, rebar.FileName, rebar.ContentType))]), default);
        Assert.Equal(["rebar.txt"], setup.Indexing.Uploaded);
        Assert.Equal(["notes.txt"], setup.Staging.Uploaded);
        Assert.Equal("knowledge-rebar.txt", staged.Single(file => file.AttachmentId == rebar.Id).ProviderFileId);
        setup.Db.ChangeTracker.Clear();

        // Deleting one knowledge entry leaves the shared file in the vector store for the other.
        DeleteAgentKnowledgeFileCommand Delete(Guid id) => new(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, id);
        Assert.True((await setup.Deletion().DeleteAsync(Delete(promoted.Value!.KnowledgeFileId), default)).IsSuccess);
        Assert.Empty(setup.ProviderCleanup.RemovedKnowledgeFiles);
        // Search hits on the shared file name the live entry only.
        Assert.Equal(["rules.txt"], (await new AgentKnowledgeFileRepository(setup.Db).ListByProviderFileIdsAsync(
            setup.Agent.TenantId, setup.Agent.Id, ["provider-notes.txt"], default)).Select(item => item.FileName));
        // The last knowledge entry leaves the vector store; the chat attachment keeps the file.
        Assert.True((await setup.Deletion().DeleteAsync(Delete(uploaded.Value!.KnowledgeFileId), default)).IsSuccess);
        Assert.Equal([("vs-1", "provider-notes.txt")], setup.ProviderCleanup.RemovedKnowledgeFiles);
        Assert.Empty(setup.ProviderCleanup.DeletedFiles);
        // Once nothing uses it, deleting the attachment deletes the provider file.
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, attachment.Id, default)).IsSuccess);
        Assert.Equal(["provider-notes.txt"], setup.ProviderCleanup.DeletedFiles);
        // A chat attachment that reused a knowledge copy keeps it: knowledge still indexes it.
        Assert.True((await setup.Attachments.DeleteAsync(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, rebar.Id, default)).IsSuccess);
        Assert.Equal(["provider-notes.txt"], setup.ProviderCleanup.DeletedFiles);
    }

    [Fact]
    public async Task Deleting_uploaded_knowledge_releases_its_file()
    {
        var setup = new Setup();
        using var content = new MemoryStream(Notes);
        var uploaded = await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id, setup.UserId, "rules.txt", "text/plain",
            Notes.Length, content, null), default);
        var knowledge = await setup.IndexedAsync(uploaded.Value!.KnowledgeFileId);
        var blob = (await setup.Db.File.AsNoTracking().SingleAsync()).BlobName;

        Assert.True((await setup.Deletion().DeleteAsync(
            new DeleteAgentKnowledgeFileCommand(setup.Agent.TenantId, setup.UserId, setup.Agent.Id, knowledge.Id), default)).IsSuccess);

        setup.Db.ChangeTracker.Clear();
        Assert.Equal(FileStatus.Deleted, (await setup.Db.File.SingleAsync()).Status);
        Assert.DoesNotContain(blob, setup.Storage.Blobs.Keys);
    }

    [Fact]
    public async Task Knowledge_deletion_refuses_running_indexing_other_agents_non_members_and_provider_failures()
    {
        var setup = new Setup();
        using var content = new MemoryStream(Notes);
        var uploaded = await setup.Knowledge().UploadAsync(new(setup.Agent.TenantId, setup.Agent.Id, setup.UserId, "rules.txt", "text/plain",
            Notes.Length, content, null), default);
        var knowledge = await setup.IndexedAsync(uploaded.Value!.KnowledgeFileId);
        DeleteAgentKnowledgeFileCommand Command(Guid? agentId = null) =>
            new(setup.Agent.TenantId, setup.UserId, agentId ?? setup.Agent.Id, knowledge.Id);

        Assert.Equal(AgentKnowledgeFileErrors.KnowledgeFileNotFound, (await setup.Deletion().DeleteAsync(Command(Guid.NewGuid()), default)).Error);
        Assert.Equal(AgentKnowledgeFileErrors.TenantMembershipRequired, (await setup.Deletion(member: false).DeleteAsync(Command(), default)).Error);
        setup.ProviderCleanup.FailingFiles[knowledge.ProviderFileId!] = true;
        Assert.Equal(AgentKnowledgeFileErrors.ProviderCleanupFailed, (await setup.Deletion().DeleteAsync(Command(), default)).Error);
        setup.Db.ChangeTracker.Clear();
        Assert.Equal(KnowledgeFileStatus.Indexed, (await setup.Db.AgentKnowledgeFile.SingleAsync()).Status);
        Assert.Equal(FileStatus.Available, (await setup.Db.File.SingleAsync()).Status);

        var running = await setup.Db.AgentKnowledgeFile.SingleAsync();
        running.Status = KnowledgeFileStatus.Ingesting;
        await setup.Db.SaveChangesAsync();
        setup.Db.ChangeTracker.Clear();
        Assert.Equal(AgentKnowledgeFileErrors.IndexingInProgress, (await setup.Deletion().DeleteAsync(Command(), default)).Error);
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, StubProxy>();
        ((StubProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    public class StubProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }
}
