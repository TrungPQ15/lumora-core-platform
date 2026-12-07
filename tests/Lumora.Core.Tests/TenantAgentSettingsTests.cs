using System.Reflection;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class TenantAgentSettingsTests
{
    private static readonly string[] Catalog =
    [
        OntologyFunctionApiNames.KnowledgeSearch, OntologyFunctionApiNames.FilesAnalyze, OntologyFunctionApiNames.ObjectsQuery
    ];

    [Fact]
    public async Task A_tenant_starts_with_the_default_categories_and_every_tool()
    {
        using var fixture = new Fixture();

        var settings = (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!;
        var again = (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!;

        Assert.Equal(TenantAgentCategoryDefaults.Names, settings.Categories.Select(category => category.Name));
        Assert.Equal(settings.Categories.Select(category => category.Id), again.Categories.Select(category => category.Id));
        Assert.Null(settings.AllowedFunctions);
        Assert.Equal(Catalog.Order(StringComparer.Ordinal), settings.Functions.Select(function => function.ApiName));
        Assert.Equal(5, await fixture.Db.Set<TenantAgentCategoryEntity>().CountAsync());
    }

    [Fact]
    public async Task Categories_are_renamed_reordered_added_and_removed_in_one_save()
    {
        using var fixture = new Fixture();
        var categories = (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!.Categories;
        var agent = await fixture.AddAgentAsync(categories[1].Id);

        var result = await fixture.Service.UpdateCategoriesAsync(fixture.TenantId, new([
            new(categories[2].Id, " Documents "),
            new(categories[0].Id, categories[0].Name),
            new(null, "Translation")
        ]), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(["Documents", "General assistant", "Translation"], result.Value!.Categories.Select(category => category.Name));
        Assert.Equal([0, 1, 2], result.Value.Categories.Select(category => category.SortOrder));
        Assert.Equal(categories[2].Id, result.Value.Categories[0].Id);
        Assert.Null((await fixture.Db.Agent.AsNoTracking().SingleAsync(x => x.Id == agent.Id)).CategoryId);
    }

    [Fact]
    public async Task The_personal_plugin_limit_starts_at_five_and_stays_between_zero_and_the_maximum()
    {
        using var fixture = new Fixture();
        Assert.Equal(AgentConnectorLimits.DefaultPersonalOn,
            (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!.PersonalPluginLimit);

        foreach (var invalid in new int?[] { null, -1, AgentConnectorLimits.MaxPersonalOn + 1 })
            Assert.Equal(TenantAgentSettingsErrors.InvalidPersonalPluginLimit,
                (await fixture.Service.UpdatePersonalPluginsAsync(fixture.TenantId, new(invalid), default)).Error);
        // 0 is a real choice and is kept.
        Assert.True((await fixture.Service.UpdatePersonalPluginsAsync(fixture.TenantId, new(0), default)).IsSuccess);
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(0, await new TenantAgentSettingsRepository(fixture.Db).GetPersonalPluginLimitAsync(fixture.TenantId, default));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("General", true)]
    public async Task Invalid_category_lists_change_nothing(string name, bool duplicate)
    {
        using var fixture = new Fixture();
        var categories = (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!.Categories;
        IReadOnlyList<TenantAgentCategoryInput> list = duplicate
            ? [new(null, name), new(null, name.ToUpperInvariant())]
            : [new(null, name)];

        var invalid = await fixture.Service.UpdateCategoriesAsync(fixture.TenantId, new(list), default);
        var foreign = await fixture.Service.UpdateCategoriesAsync(fixture.TenantId, new([new(Guid.NewGuid(), "Other")]), default);
        var tooMany = await fixture.Service.UpdateCategoriesAsync(fixture.TenantId,
            new(Enumerable.Range(0, 51).Select(index => new TenantAgentCategoryInput(null, $"C{index}")).ToArray()), default);

        Assert.Equal(duplicate ? TenantAgentSettingsErrors.DuplicateCategoryName : TenantAgentSettingsErrors.InvalidCategoryName, invalid.Error);
        Assert.Equal(TenantAgentSettingsErrors.UnknownCategory, foreign.Error);
        Assert.Equal(TenantAgentSettingsErrors.TooManyCategories, tooMany.Error);
        Assert.Equal(categories.Select(category => category.Name),
            (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!.Categories.Select(category => category.Name));
    }

    [Fact]
    public async Task Allowed_tools_are_stored_in_catalog_order_and_null_allows_all_again()
    {
        using var fixture = new Fixture();

        var narrowed = await fixture.Service.UpdateFunctionsAsync(fixture.TenantId,
            new([OntologyFunctionApiNames.ObjectsQuery, OntologyFunctionApiNames.FilesAnalyze]), default);
        var unknown = await fixture.Service.UpdateFunctionsAsync(fixture.TenantId, new(["orders.delete"]), default);
        var twice = await fixture.Service.UpdateFunctionsAsync(fixture.TenantId,
            new([OntologyFunctionApiNames.FilesAnalyze, OntologyFunctionApiNames.FilesAnalyze]), default);

        Assert.Equal([OntologyFunctionApiNames.FilesAnalyze, OntologyFunctionApiNames.ObjectsQuery], narrowed.Value!.AllowedFunctions);
        Assert.Equal(TenantAgentSettingsErrors.UnknownFunction, unknown.Error);
        Assert.Equal(TenantAgentSettingsErrors.UnknownFunction, twice.Error);
        Assert.Null((await fixture.Service.UpdateFunctionsAsync(fixture.TenantId, new(null), default)).Value!.AllowedFunctions);
    }

    [Fact]
    public async Task Runs_and_the_agent_editor_only_offer_the_tenant_tools()
    {
        using var fixture = new Fixture();
        await fixture.Service.UpdateFunctionsAsync(fixture.TenantId, new([OntologyFunctionApiNames.FilesAnalyze]), default);
        var context = new OntologyFunctionContext(fixture.TenantId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), new OntologyCitationScope(), [], null);

        var tools = await fixture.Registry.GetAvailableToolsAsync(context, Catalog, default);
        var editorCatalog = await fixture.Registry.CatalogForTenantAsync(fixture.TenantId, default);
        var otherTenant = await fixture.Registry.CatalogForTenantAsync(Guid.NewGuid(), default);

        Assert.Equal([OntologyFunctionApiNames.FilesAnalyze], tools.Select(tool => tool.ApiName));
        Assert.Equal([OntologyFunctionApiNames.FilesAnalyze], editorCatalog.Select(function => function.ApiName));
        Assert.Equal(3, otherTenant.Count);
    }

    [Fact]
    public async Task Agents_take_a_tenant_category_and_cannot_gain_tools_the_tenant_does_not_offer()
    {
        using var fixture = new Fixture();
        var categories = (await fixture.Service.GetAsync(fixture.TenantId, default)).Value!.Categories;
        var otherTenant = new Fixture();
        var foreignCategory = (await otherTenant.Service.GetAsync(otherTenant.TenantId, default)).Value!.Categories[0];
        otherTenant.Dispose();
        var agents = fixture.Agents();

        var created = await agents.CreateAsync(fixture.Create(categories[3].Id, null), default);
        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal(categories[3].Id, created.Value!.CategoryId);
        Assert.Equal("Voice assistant", created.Value.CategoryName);
        Assert.Equal(AgentErrors.CategoryNotFound, (await agents.CreateAsync(fixture.Create(Guid.NewGuid(), null), default)).Error);
        Assert.Equal(AgentErrors.CategoryNotFound, (await agents.CreateAsync(fixture.Create(foreignCategory.Id, null), default)).Error);

        await fixture.Service.UpdateFunctionsAsync(fixture.TenantId, new([OntologyFunctionApiNames.FilesAnalyze]), default);
        // New agents get the default tools the tenant still offers.
        var narrow = await agents.CreateAsync(fixture.Create(null, null), default);
        Assert.Equal([OntologyFunctionApiNames.FilesAnalyze], narrow.Value!.Functions);
        Assert.Equal(AgentErrors.FunctionNotAllowed,
            (await agents.CreateAsync(fixture.Create(null, [OntologyFunctionApiNames.ObjectsQuery]), default)).Error);

        // The earlier agent keeps a tool the tenant no longer offers, but cannot add another one.
        var kept = await agents.UpdateAsync(fixture.Update(created.Value, created.Value.Functions!), default);
        Assert.True(kept.IsSuccess, kept.Error?.Message);
        var added = await agents.UpdateAsync(fixture.Update(created.Value,
            [.. created.Value.Functions!.Where(name => name != OntologyFunctionApiNames.ObjectsQuery)]), default);
        Assert.True(added.IsSuccess);
        Assert.Equal(AgentErrors.FunctionNotAllowed,
            (await agents.UpdateAsync(fixture.Update(created.Value, [.. added.Value!.Functions!, OntologyFunctionApiNames.ObjectsQuery]), default)).Error);
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid UserId { get; } = Guid.NewGuid();
        public OntologyFunctionRegistry Registry { get; }
        public TenantAgentSettingsService Service { get; }
        private readonly AiModelDeploymentEntity _model = new()
        {
            DisplayName = "Chat",
            Type = AiModelType.Chat,
            ModelName = "model",
            DeploymentName = $"model-{Guid.NewGuid():N}",
            IsEnabled = true,
            IsVisibleToAdmins = true,
            InputUsdPerMillionTokens = 1,
            OutputUsdPerMillionTokens = 2
        };

        public Fixture()
        {
            Db.Add(new TenantEntity { Id = TenantId, Name = "Bike rental", Slug = $"bike-{TenantId:N}" });
            Db.Add(_model);
            Db.SaveChanges();
            var settings = new TenantAgentSettingsRepository(Db);
            Registry = new OntologyFunctionRegistry(Catalog.Select(name => new NamedFunction(name)).ToArray(),
                Options.Create(new AgentRuntimeOptions()), NullLogger<OntologyFunctionRegistry>.Instance, settings);
            Service = new TenantAgentSettingsService(settings, new TenantRepository(Db), Registry, new UnitOfWork(Db),
                Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? UserId : null));
        }

        public AgentCommandService Agents() => new(
            new AgentRepository(Db), new AiModelDeploymentRepository(Db), new UnitOfWork(Db),
            new CreateAgentCommandValidator(), new UpdateAgentCommandValidator(),
            new ArchiveAgentCommandValidator(), new PublishAgentCommandValidator(),
            OntologyTestServices.Scope(Db, UserId), new TenantAgentSettingsRepository(Db));

        public CreateAgentCommand Create(Guid? categoryId, IReadOnlyList<string>? functions) => new(
            TenantId, UserId, $"Agent {Guid.NewGuid():N}", null, categoryId, null,
            [new AgentDeploymentModelRequest(_model.Id, true)], Functions: functions);

        public UpdateAgentCommand Update(AgentResponse agent, IReadOnlyList<string> functions) => new(
            agent.Id, TenantId, agent.Name, null, agent.CategoryId, null, Functions: functions);

        public async Task<AgentEntity> AddAgentAsync(Guid categoryId)
        {
            var agent = new AgentEntity { TenantId = TenantId, CreatedByUserId = UserId, Name = "Rentals", CategoryId = categoryId };
            Db.Add(agent);
            await Db.SaveChangesAsync();
            return agent;
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class NamedFunction(string apiName) : IOntologyFunction
    {
        public string ApiName => apiName;
        public string DisplayName => apiName;
        public string Description => "Stub.";
        public string ParameterSchema => """{"type":"object","properties":{},"additionalProperties":false}""";
        public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
            Task.FromResult(true);
        public string SummarizeInput(JsonElement arguments) => "";
        public Task<OntologyFunctionResult> ExecuteAsync(
            OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken) =>
            Task.FromResult(OntologyFunctionResult.Success("ok"));
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, BankTransferServiceTests.Handler>();
        ((BankTransferServiceTests.Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }
}
