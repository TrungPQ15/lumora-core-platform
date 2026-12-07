using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class OntologyFunctionTests
{
    private static OntologyFunctionContext Context(Guid? tenantId = null, Guid? agentId = null, OntologyCitationScope? scope = null) =>
        new(tenantId ?? Guid.NewGuid(), Guid.NewGuid(), agentId ?? Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            scope ?? new OntologyCitationScope());

    private static OntologyFunctionRegistry Registry(params IOntologyFunction[] functions) =>
        new(functions, Options.Create(new AgentRuntimeOptions { FunctionTimeoutSeconds = 1 }),
            NullLogger<OntologyFunctionRegistry>.Instance);

    [Fact]
    public async Task Available_functions_are_offered_with_provider_safe_tool_names()
    {
        var registry = Registry(new StubFunction("knowledge.search"), new StubFunction("files.analyze") { Available = false });

        var tool = Assert.Single(await registry.GetAvailableToolsAsync(Context(), ["knowledge.search", "files.analyze"], default));

        Assert.Equal("knowledge_search", tool.ToolName);
        Assert.Equal("knowledge.search", tool.ApiName);
        Assert.Equal(StubFunction.Schema, tool.ParameterSchema);
    }

    [Fact]
    public async Task Only_functions_the_agent_selected_are_offered()
    {
        var registry = Registry(new StubFunction("knowledge.search"), new FilesAnalyzeFunction());
        var staged = Context() with { StagedFiles = [new(Guid.NewGuid(), "projects.csv", "text/csv", "file-1")] };

        Assert.Empty(await registry.GetAvailableToolsAsync(staged, [], default));
        var tool = Assert.Single(await registry.GetAvailableToolsAsync(staged, ["files.analyze"], default));
        Assert.Equal("files.analyze", tool.ApiName);
        Assert.Equal(OntologyFunctionKind.ProviderHosted, tool.Kind);
        Assert.Equal(2, (await registry.GetAvailableToolsAsync(staged, ["files.analyze", "knowledge.search"], default)).Count);
    }

    [Fact]
    public async Task File_analysis_needs_staged_files_and_is_never_run_by_the_app()
    {
        var registry = Registry(new FilesAnalyzeFunction());

        Assert.Empty(await registry.GetAvailableToolsAsync(Context(), ["files.analyze"], default));
        Assert.Empty(await registry.GetAvailableToolsAsync(Context() with { StagedFiles = [] }, ["files.analyze"], default));
        // Where the reply delivers generated files (direct chat), the sandbox is offered without files to create them.
        Assert.Single(await registry.GetAvailableToolsAsync(Context() with { CanCreateFiles = true }, ["files.analyze"], default));
        Assert.Empty(await registry.GetAvailableToolsAsync(Context() with { CanCreateFiles = true }, [], default));
        // The provider runs the code interpreter; a model call by its tool name is refused, not executed.
        var invocation = await registry.InvokeAsync(Context(), "files_analyze", "{}", default);
        Assert.False(invocation.Result.Succeeded);
        Assert.Equal(OntologyFunctionErrorCodes.UnknownFunction, invocation.Result.ErrorCode);
    }

    [Fact]
    public void The_catalog_lists_every_registered_function_with_its_kind()
    {
        var catalog = Registry(new FilesAnalyzeFunction(), new StubFunction("knowledge.search")).Catalog;

        Assert.Equal(["files.analyze", "knowledge.search"], catalog.Select(item => item.ApiName));
        Assert.Equal([OntologyFunctionKind.ProviderHosted, OntologyFunctionKind.AppExecuted], catalog.Select(item => item.Kind));
        Assert.Equal("Code interpreter", catalog[0].DisplayName);
    }

    [Theory]
    [InlineData("# Sum the volume\nprint(1)", "Sum the volume")]
    [InlineData("import pandas as pd\n\n# Load the workbook\ndf = 1", "Load the workbook")]
    [InlineData("df.head()\nprint(df)", "df.head()")]
    [InlineData("#\n#   \nx = 1", "x = 1")]
    [InlineData("a=1\nb=2\nc=3\nd=4\ne=5\n# Too late", "a=1")]
    [InlineData("", "")]
    public void Code_steps_are_summarized_by_their_first_comment(string code, string expected) =>
        Assert.Equal(expected, AgentRunLoop.SummarizeCode(code));

    [Fact]
    public void Colliding_or_invalid_function_names_are_rejected_at_registration()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Registry(new StubFunction("knowledge.search"), new StubFunction("knowledge_search")));
        Assert.Throws<InvalidOperationException>(() => Registry(new StubFunction("knowledge search")));
    }

    [Fact]
    public async Task Unknown_tools_are_reported_to_the_model_without_running_anything()
    {
        var function = new StubFunction("knowledge.search");
        var invocation = await Registry(function).InvokeAsync(Context(), "drop_tables", "{}", default);

        Assert.False(invocation.Result.Succeeded);
        Assert.Equal(OntologyFunctionErrorCodes.UnknownFunction, invocation.Result.ErrorCode);
        Assert.Equal(0, function.Calls);
    }

    [Theory]
    [InlineData("not json", "not valid JSON")]
    [InlineData("[1]", "must be a JSON object")]
    [InlineData("{}", "'query' is required")]
    [InlineData("""{"query":null}""", "'query' is required")]
    [InlineData("""{"query":42}""", "'query' must be a string")]
    [InlineData("""{"query":"  "}""", "at least 1")]
    [InlineData("""{"query":"ok","extra":1}""", "'extra' is not a supported argument")]
    [InlineData("""{"query":"ok","limit":0}""", "'limit' must be at least 1")]
    [InlineData("""{"query":"ok","limit":1.5}""", "'limit' must be an integer")]
    public async Task Invalid_arguments_are_explained_to_the_model_without_running_the_function(string arguments, string expected)
    {
        var function = new StubFunction("knowledge.search");
        var invocation = await Registry(function).InvokeAsync(Context(), "knowledge_search", arguments, default);

        Assert.Equal(OntologyFunctionErrorCodes.InvalidArguments, invocation.Result.ErrorCode);
        Assert.Contains(expected, invocation.Result.ModelContent);
        Assert.Equal(0, function.Calls);
    }

    [Fact]
    public async Task Long_queries_are_rejected_by_the_schema_limit()
    {
        var invocation = await Registry(new StubFunction("knowledge.search")).InvokeAsync(
            Context(), "knowledge_search", JsonSerializer.Serialize(new { query = new string('a', 501) }), default);
        Assert.Contains("at most 500", invocation.Result.ModelContent);
    }

    [Fact]
    public async Task Valid_calls_run_once_and_carry_a_bounded_input_summary()
    {
        var function = new StubFunction("knowledge.search");
        var invocation = await Registry(function).InvokeAsync(
            Context(), "knowledge_search", JsonSerializer.Serialize(new { query = new string('q', 400) }), default);

        Assert.True(invocation.Result.Succeeded);
        Assert.Equal(1, function.Calls);
        Assert.Equal(200, invocation.InputSummary.Length);
        Assert.EndsWith("…", invocation.InputSummary);
    }

    [Fact]
    public async Task A_slow_function_times_out_as_a_failure_the_model_can_see()
    {
        var invocation = await Registry(new StubFunction("knowledge.search") { Hang = true })
            .InvokeAsync(Context(), "knowledge_search", """{"query":"x"}""", default);

        Assert.Equal(OntologyFunctionErrorCodes.FunctionTimeout, invocation.Result.ErrorCode);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_instead_of_becoming_a_timeout()
    {
        using var cancellation = new CancellationTokenSource();
        var running = Registry(new StubFunction("knowledge.search") { Hang = true })
            .InvokeAsync(Context(), "knowledge_search", """{"query":"x"}""", cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task Unexpected_function_exceptions_become_failures()
    {
        var invocation = await Registry(new StubFunction("knowledge.search") { Throw = true })
            .InvokeAsync(Context(), "knowledge_search", """{"query":"x"}""", default);

        Assert.Equal(OntologyFunctionErrorCodes.FunctionFailed, invocation.Result.ErrorCode);
        Assert.DoesNotContain("secret", invocation.Result.ModelContent);
    }

    [Fact]
    public async Task Knowledge_search_is_unavailable_without_a_vector_store()
    {
        using var knowledge = new KnowledgeFixture(withVectorStore: false);
        var context = knowledge.Context();

        Assert.False(await knowledge.Function.IsAvailableAsync(context, default));
        var result = await knowledge.Function.ExecuteAsync(context, Args("anything"), default);
        Assert.Equal(KnowledgeSearchFunction.NoKnowledge, result.ErrorCode);
        Assert.Empty(knowledge.Search.Queries);
    }

    [Fact]
    public async Task Knowledge_search_returns_only_this_agents_files_with_run_wide_markers()
    {
        using var knowledge = new KnowledgeFixture();
        var own = knowledge.AddFile("file-own", "report_2024.pdf");
        knowledge.AddFile("file-other-agent", "other.pdf", otherAgent: true);
        knowledge.Search.Hits =
        [
            new("file-own", "provider-name.pdf", "Shot blasting at 100 kg/m2 met the target.", 0.9),
            new("file-other-agent", "other.pdf", "Another agent's secret.", 0.8),
            new("file-unknown", "unknown.pdf", "Not ours.", 0.7)
        ];
        var scope = new OntologyCitationScope();
        var context = knowledge.Context(scope);

        var first = await knowledge.Function.ExecuteAsync(context, Args("shot blasting"), default);
        knowledge.Search.Hits =
        [
            new("file-own", "provider-name.pdf", "Shot blasting at 100 kg/m2 met the target.", 0.9),
            new("file-own", "provider-name.pdf", "Specimens at 50 kg/m2 failed.", 0.6)
        ];
        var second = await knowledge.Function.ExecuteAsync(context, Args("50 kg"), default);

        Assert.True(first.Succeeded);
        Assert.Contains("[S1] report_2024.pdf", first.ModelContent);
        Assert.DoesNotContain("secret", first.ModelContent);
        Assert.DoesNotContain("Not ours", first.ModelContent);
        Assert.Contains("[S1] report_2024.pdf", second.ModelContent);
        Assert.Contains("[S2] report_2024.pdf", second.ModelContent);
        Assert.Equal(["S1", "S2"], scope.Citations.Select(citation => citation.Marker));
        Assert.All(scope.Citations, citation => Assert.Equal(own.Id, citation.KnowledgeFileId));
        Assert.Equal(8, knowledge.Search.MaxResults);
        Assert.Equal("vs-agent", knowledge.Search.VectorStoreId);
        var stored = JsonDocument.Parse(first.Output!).RootElement;
        Assert.Equal("S1", Assert.Single(stored.EnumerateArray()).GetProperty("marker").GetString());
    }

    [Fact]
    public async Task Knowledge_search_with_no_matches_succeeds_with_an_explicit_message()
    {
        using var knowledge = new KnowledgeFixture();
        var result = await knowledge.Function.ExecuteAsync(knowledge.Context(), Args("nothing"), default);

        Assert.True(result.Succeeded);
        Assert.Contains("No matching passages", result.ModelContent);
    }

    [Fact]
    public async Task Knowledge_search_provider_failures_are_failures_not_empty_results()
    {
        using var knowledge = new KnowledgeFixture();
        knowledge.Search.Fail = true;
        var result = await knowledge.Function.ExecuteAsync(knowledge.Context(), Args("x"), default);

        Assert.False(result.Succeeded);
        Assert.Equal(KnowledgeSearchFunction.SearchFailed, result.ErrorCode);
    }

    [Fact]
    public async Task Knowledge_search_bounds_long_passages()
    {
        using var knowledge = new KnowledgeFixture();
        knowledge.AddFile("file-own", "long.pdf");
        knowledge.Search.Hits = [new("file-own", "long.pdf", new string('x', 10_000), 0.9)];
        var scope = new OntologyCitationScope();

        var result = await knowledge.Function.ExecuteAsync(knowledge.Context(scope), Args("x"), default);

        Assert.True(result.ModelContent.Length < 2_500);
        Assert.Contains("…", result.ModelContent);
        Assert.Equal(KnowledgeSearchFunction.MaxQuoteLength, Assert.Single(scope.Citations).Quote.Length);
    }

    private static JsonElement Args(string query) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { query })).RootElement.Clone();

    private sealed class StubFunction(string apiName) : IOntologyFunction
    {
        public const string Schema =
            """{"type":"object","properties":{"query":{"type":"string","minLength":1,"maxLength":500},"limit":{"type":"integer","minimum":1}},"required":["query"],"additionalProperties":false}""";

        public bool Available { get; init; } = true;
        public bool Hang { get; init; }
        public bool Throw { get; init; }
        public int Calls { get; private set; }
        public string ApiName => apiName;
        public string DisplayName => apiName;
        public string Description => "Stub.";
        public string ParameterSchema => Schema;

        public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
            Task.FromResult(Available);

        public string SummarizeInput(JsonElement arguments) => arguments.GetProperty("query").GetString()!;

        public async Task<OntologyFunctionResult> ExecuteAsync(
            OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throw) throw new InvalidOperationException("secret detail");
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            return OntologyFunctionResult.Success("ok");
        }
    }

    private sealed class KnowledgeFixture : IDisposable
    {
        private readonly CoreTestDbContext _db = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid AgentId { get; } = Guid.NewGuid();
        public RecordingSearch Search { get; } = new();
        public KnowledgeSearchFunction Function { get; }

        public KnowledgeFixture(bool withVectorStore = true)
        {
            _db.Add(new AgentProviderBindingEntity
            {
                AgentId = AgentId,
                TenantId = TenantId,
                Provider = AgentProviderNames.MicrosoftFoundry,
                ProviderVectorStoreId = withVectorStore ? "vs-agent" : null,
                ModelDeploymentName = "model",
                RuntimeType = AgentRuntimeType.Prompt,
                InteractionMode = AgentInteractionMode.Text,
                IsActive = true,
                Status = AgentProviderBindingStatus.Ready
            });
            _db.SaveChanges();
            Function = new(new AgentProviderBindingRepository(_db), new AgentKnowledgeFileRepository(_db), Search,
                Options.Create(new AgentRuntimeOptions()));
        }

        public OntologyFunctionContext Context(OntologyCitationScope? scope = null) =>
            new(TenantId, Guid.NewGuid(), AgentId, Guid.NewGuid(), Guid.NewGuid(), scope ?? new OntologyCitationScope());

        public AgentKnowledgeFileEntity AddFile(string providerFileId, string fileName, bool otherAgent = false)
        {
            var file = new AgentKnowledgeFileEntity
            {
                TenantId = TenantId,
                AgentId = otherAgent ? Guid.NewGuid() : AgentId,
                ProviderFileId = providerFileId,
                FileName = fileName,
                File = TestFiles.Stored(_db, TenantId, fileName, purpose: Lumora.Core.Domain.Enums.FilePurpose.Knowledge),
                ContentType = "application/pdf",
                Status = KnowledgeFileStatus.Indexed
            };
            _db.Add(file);
            _db.SaveChanges();
            return file;
        }

        public void Dispose() => _db.Dispose();
    }

    private sealed class RecordingSearch : IKnowledgeSearchService
    {
        public IReadOnlyList<KnowledgeSearchHit> Hits { get; set; } = [];
        public bool Fail { get; set; }
        public List<string> Queries { get; } = [];
        public int MaxResults { get; private set; }
        public string? VectorStoreId { get; private set; }

        public Task<Result<IReadOnlyList<KnowledgeSearchHit>>> SearchAsync(
            string vectorStoreId, string query, int maxResults, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            MaxResults = maxResults;
            VectorStoreId = vectorStoreId;
            return Task.FromResult(Fail
                ? Result<IReadOnlyList<KnowledgeSearchHit>>.Failure(AgentChatErrors.KnowledgeSearchUnavailable)
                : Result<IReadOnlyList<KnowledgeSearchHit>>.Success(Hits));
        }
    }
}
