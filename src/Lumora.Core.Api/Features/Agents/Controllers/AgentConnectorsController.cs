using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

/// <summary>
/// The current workspace's MCP connectors (Phase 18): anyone who can view agents lists them to choose from; people who
/// manage agent tools (CAN_MANAGE_AGENT_TOOLS) add, change and remove them. Tokens are write-only.
/// </summary>
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.AgentConnectors)]
public sealed class AgentConnectorsController(IAgentConnectorService connectors, TenantRequestScope scope,
    Lumora.Core.Application.Features.Agents.Plugins.IAgentPluginSignIn signIn,
    Lumora.Core.Application.Features.Agents.Plugins.ISkillImportService skills) : ControllerBase
{
    private const long MaxArchiveRequestBytes = Lumora.Core.Application.Features.Agents.Plugins.SkillPackageLimits.MaxArchiveBytes + 64 * 1024;

    [HttpPost("skills/preview")]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("List the skills (folders with SKILL.md) in a public GitHub folder (Phase 21)")]
    public Task<ActionResult<SkillPreviewResponse>> PreviewSkills(ImportSkillsRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => skills.PreviewAsync(tenantId, request.GitHubUrl, null, cancellationToken), cancellationToken);

    [HttpPost("skills/preview-upload")]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [RequestSizeLimit(MaxArchiveRequestBytes)]
    [EndpointSummary("List the skills in an uploaded .zip or .skill archive")]
    public async Task<ActionResult<SkillPreviewResponse>> PreviewUploadedSkills(IFormFile file, CancellationToken cancellationToken)
    {
        await using var stream = file.OpenReadStream();
        return await this.RunAsync(scope, (tenantId, _) => skills.PreviewAsync(tenantId, null, stream, cancellationToken), cancellationToken);
    }

    [HttpPost("skills/import")]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Import skills from a public GitHub folder as plugins; importing again replaces them")]
    public Task<ActionResult<IReadOnlyList<AgentConnectorResponse>>> ImportSkills(ImportSkillsRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => skills.ImportAsync(tenantId, request.GitHubUrl, null, request.Names, cancellationToken), cancellationToken);

    [HttpPost("skills/import-upload")]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [RequestSizeLimit(MaxArchiveRequestBytes)]
    [EndpointSummary("Import skills from an uploaded .zip or .skill archive; names (comma-separated) picks some")]
    public async Task<ActionResult<IReadOnlyList<AgentConnectorResponse>>> ImportUploadedSkills(IFormFile file, [FromQuery] string? names,
        CancellationToken cancellationToken)
    {
        await using var stream = file.OpenReadStream();
        var chosen = string.IsNullOrWhiteSpace(names) ? null
            : names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return await this.RunAsync(scope, (tenantId, _) => skills.ImportAsync(tenantId, null, stream, chosen, cancellationToken), cancellationToken);
    }

    [HttpGet("catalog")]
    [Authorize(Policy = Permissions.Agent.View)]
    [EndpointSummary("Known public MCP servers that can be added as plugins, and the redirect address to register (Phase 20)")]
    public async Task<ActionResult<AgentPluginCatalogResponse>> Catalog(
        [FromServices] Lumora.Core.Application.Features.Agents.Plugins.IAgentPluginCatalogService catalog, CancellationToken cancellationToken) =>
        Ok(await catalog.ListForWorkspaceAsync(cancellationToken));

    [HttpGet("mine")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("The plugins that ask each person to sign in, and whether you have")]
    public Task<ActionResult<IReadOnlyList<AgentPluginConnectionResponse>>> Mine(CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
            Result<IReadOnlyList<AgentPluginConnectionResponse>>.Success(await signIn.ListMineAsync(tenantId, userId, null, cancellationToken)),
            cancellationToken);

    [HttpPost("{connectorId:guid}/connect")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Start signing in to a plugin; open the returned address in the browser")]
    public Task<ActionResult<ConnectAgentPluginResponse>> Connect(Guid connectorId,
        ConnectAgentPluginRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
        {
            var started = await signIn.StartAsync(tenantId, userId, connectorId, request.ReturnPath, cancellationToken);
            return started.IsSuccess
                ? Result<ConnectAgentPluginResponse>.Success(new(started.Value!))
                : Result<ConnectAgentPluginResponse>.Failure(started.Error!);
        }, cancellationToken);

    // The service redirects here without the app's credentials; the encrypted state names the workspace, person and plugin.
    [HttpGet("oauth/callback")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error,
        CancellationToken cancellationToken) =>
        Redirect(await signIn.CompleteAsync(code, state, error, cancellationToken));

    [HttpDelete("{connectorId:guid}/connection")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Sign out of a plugin; its stored access is deleted")]
    public Task<ActionResult<bool>> Disconnect(Guid connectorId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => signIn.DisconnectAsync(tenantId, userId, connectorId, cancellationToken), cancellationToken);

    [HttpGet("personal")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("The plugins the workspace supports, with the ones you added or turned off and your limit")]
    public Task<ActionResult<AgentPersonalPluginsResponse>> Personal(
        [FromServices] IAgentPersonalPluginService personal, [FromServices] IAgentChatQueryService chat,
        [FromServices] IAgentAccessService access, CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
        {
            // Which agents bring a plugin: only agents the caller may chat with are named.
            var available = await chat.ListAvailableAsync(tenantId, cancellationToken);
            if (!available.IsSuccess) return Result<AgentPersonalPluginsResponse>.Failure(available.Error!);
            var uses = (await access.FilterChattableAsync(tenantId, userId, available.Value!, cancellationToken))
                .Select(agent => new AgentPluginUse(agent.Name, agent.PluginIds ?? [], agent.PersonalPlugins)).ToArray();
            return Result<AgentPersonalPluginsResponse>.Success(await personal.ListAsync(tenantId, userId, uses, cancellationToken));
        }, cancellationToken);

    [HttpPost("{connectorId:guid}/personal")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Add a plugin to your own; it is turned on when your limit allows")]
    public Task<ActionResult<bool>> AddPersonal(Guid connectorId, [FromServices] IAgentPersonalPluginService personal,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => personal.AddAsync(tenantId, userId, connectorId, cancellationToken), cancellationToken);

    [HttpPut("{connectorId:guid}/personal")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Turn a plugin on or off for your chats; your sign-in is kept")]
    public Task<ActionResult<bool>> SetPersonal(Guid connectorId, SetAgentPersonalPluginRequest request,
        [FromServices] IAgentPersonalPluginService personal, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => personal.SetOnAsync(tenantId, userId, connectorId, request.On, cancellationToken),
            cancellationToken);

    [HttpDelete("{connectorId:guid}/personal")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Remove a plugin from your own and delete your sign-in to it")]
    public Task<ActionResult<bool>> RemovePersonal(Guid connectorId, [FromServices] IAgentPersonalPluginService personal,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => personal.RemoveAsync(tenantId, userId, connectorId, cancellationToken), cancellationToken);

    [HttpGet]
    [Authorize(Policy = Permissions.Agent.View)]
    [EndpointSummary("List this workspace's MCP connectors (tokens are never returned)")]
    public Task<ActionResult<IReadOnlyList<AgentConnectorResponse>>> List(CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, _) =>
            Result<IReadOnlyList<AgentConnectorResponse>>.Success(await connectors.ListAsync(tenantId, cancellationToken)), cancellationToken);

    [HttpPost]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Add an MCP connector agents of this workspace can choose")]
    public Task<ActionResult<AgentConnectorResponse>> Create(SaveAgentConnectorRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => connectors.CreateAsync(tenantId, request, cancellationToken), cancellationToken);

    [HttpPut("{connectorId:guid}")]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Change an MCP connector; a null token keeps the stored one and an empty token removes it")]
    public Task<ActionResult<AgentConnectorResponse>> Update(Guid connectorId, SaveAgentConnectorRequest request,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => connectors.UpdateAsync(tenantId, connectorId, request, cancellationToken), cancellationToken);

    [HttpGet("allowed-tools")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("The connector tools you chose to always allow (Phase 19)")]
    public Task<ActionResult<IReadOnlyList<AgentToolGrantResponse>>> AllowedTools(CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
            Result<IReadOnlyList<AgentToolGrantResponse>>.Success(await connectors.ListGrantsAsync(tenantId, userId, cancellationToken)),
            cancellationToken);

    [HttpDelete("allowed-tools/{grantId:guid}")]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Ask again before the agent uses this tool")]
    public Task<ActionResult<bool>> RemoveAllowedTool(Guid grantId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => connectors.RemoveGrantAsync(tenantId, userId, grantId, cancellationToken), cancellationToken);

    [HttpDelete("{connectorId:guid}")]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Remove an MCP connector; agents that chose it stop using it")]
    public Task<ActionResult<bool>> Delete(Guid connectorId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => connectors.DeleteAsync(tenantId, connectorId, cancellationToken), cancellationToken);
}

/// <summary>What an agent remembers about the caller (Phase 18): only the caller's own memories, never anyone else's.</summary>
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.Agents)]
public sealed class AgentMemoriesController(IAgentMemoryService memories, TenantRequestScope scope) : ControllerBase
{
    [HttpGet(ApiRoutes.AgentMemories)]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("What the agent remembers about you, oldest first")]
    public Task<ActionResult<IReadOnlyList<AgentMemoryResponse>>> Mine(Guid agentId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
            Result<IReadOnlyList<AgentMemoryResponse>>.Success(await memories.ListMineAsync(tenantId, userId, agentId, cancellationToken)),
            cancellationToken);

    [HttpDelete(ApiRoutes.AgentMemory)]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Make the agent forget one thing it remembers about you")]
    public Task<ActionResult<int>> Forget(Guid agentId, Guid memoryId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
            Result<int>.Success(await memories.DeleteMineAsync(tenantId, userId, agentId, memoryId, cancellationToken)), cancellationToken);

    [HttpDelete(ApiRoutes.AgentMemories)]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Make the agent forget everything it remembers about you")]
    public Task<ActionResult<int>> ForgetAll(Guid agentId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, userId) =>
            Result<int>.Success(await memories.DeleteMineAsync(tenantId, userId, agentId, null, cancellationToken)), cancellationToken);
}
