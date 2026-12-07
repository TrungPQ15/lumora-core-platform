using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentCommandService(
    IAgentRepository agentRepository,
    IAiModelDeploymentRepository modelDeploymentRepository,
    IUnitOfWork unitOfWork,
    IValidator<CreateAgentCommand> createValidator,
    IValidator<UpdateAgentCommand> updateValidator,
    IValidator<ArchiveAgentCommand> archiveValidator,
    IValidator<PublishAgentCommand> publishValidator,
    IAgentOntologyScopeService ontologyScope,
    ITenantAgentSettingsRepository? tenantAgentSettings = null,
    IAgentVersionRepository? versions = null) : IAgentCommandService
{
    public async Task<Result<AgentResponse>> CreateAsync(
        CreateAgentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await createValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AgentResponse>.Failure(AgentValidation.Error(validation));
        }

        if (await agentRepository.ExistsByNameForTenantAsync(
                command.TenantId, command.Name.Trim(), null, cancellationToken))
        {
            return Result<AgentResponse>.Failure(AgentErrors.NameAlreadyExists);
        }

        var modelValidationError = await ValidateDeploymentModelsAsync(
            command.DeploymentModels,
            cancellationToken);
        if (modelValidationError is not null)
        {
            return Result<AgentResponse>.Failure(modelValidationError);
        }

        if (await CategoryErrorAsync(command.TenantId, command.CategoryId, cancellationToken) is { } categoryError)
            return Result<AgentResponse>.Failure(categoryError);
        var allowedFunctions = await AllowedFunctionsAsync(command.TenantId, cancellationToken);
        var functions = command.Functions ??
            OntologyFunctionApiNames.Defaults.Where(name => allowedFunctions?.Contains(name) != false).ToArray();
        if (DisallowedFunction(functions, allowedFunctions, []) is { } functionError)
            return Result<AgentResponse>.Failure(functionError);

        var now = DateTime.UtcNow;
        var agent = new AgentEntity
        {
            TenantId = command.TenantId,
            CreatedByUserId = command.CreatedByUserId,
            Name = command.Name.Trim(),
            Description = command.Description?.Trim(),
            CategoryId = command.CategoryId,
            Instructions = command.Instructions?.Trim(),
            // App-owned definition: chat sends it to the selected model per turn, so no provider provisioning is needed.
            Status = AgentStatus.Ready,
            Visibility = command.Visibility,
            IsPublished = false,
            Metadata = command.Metadata,
            SessionSetup = Sessions.AgentSessionSetupJson.Write(command.SessionSetup),
            CreatedAt = now,
            UpdatedAt = now
        };

        SetConfiguration(agent, command.TenantId, command.DeploymentModels, now);
        SetFunctions(agent, functions, now);
        if (await ontologyScope.ApplyAsync(agent, command.Ontology, command.CreatedByUserId, cancellationToken) is { } scopeError)
            return Result<AgentResponse>.Failure(scopeError);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await agentRepository.AddAsync(agent, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var persistedAgent = await agentRepository.GetByIdForTenantAsync(
            agent.Id,
            command.TenantId,
            cancellationToken) ?? throw new InvalidOperationException("The newly created agent could not be reloaded.");
        var defaultModel = persistedAgent.DeploymentModels.Single(model => model.IsEnabled && model.IsDefault);
        persistedAgent.ProviderBindings.Add(new AgentProviderBindingEntity
        {
            TenantId = persistedAgent.TenantId,
            AgentId = persistedAgent.Id,
            Provider = AgentProviderNames.MicrosoftFoundry,
            ModelDeploymentName = defaultModel.AiModelDeployment.DeploymentName,
            RuntimeType = AgentRuntimeType.Prompt,
            InteractionMode = AgentInteractionMode.Text,
            Status = AgentProviderBindingStatus.Ready,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result<AgentResponse>.Success(Map(persistedAgent));
    }

    public async Task<Result<AgentResponse>> UpdateAsync(
        UpdateAgentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await updateValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AgentResponse>.Failure(AgentValidation.Error(validation));
        }

        var agent = await agentRepository.GetByIdForTenantAsync(
            command.Id, command.TenantId, cancellationToken);
        if (agent is null)
        {
            return Result<AgentResponse>.Failure(AgentErrors.NotFound);
        }

        if (agent.Status == AgentStatus.Archived)
        {
            return Result<AgentResponse>.Failure(AgentErrors.InvalidState);
        }

        if (await agentRepository.ExistsByNameForTenantAsync(
                command.TenantId, command.Name.Trim(), command.Id, cancellationToken))
        {
            return Result<AgentResponse>.Failure(AgentErrors.NameAlreadyExists);
        }

        if (command.DeploymentModels is not null)
        {
            var modelValidationError = await ValidateDeploymentModelsAsync(
                command.DeploymentModels,
                cancellationToken);
            if (modelValidationError is not null)
            {
                return Result<AgentResponse>.Failure(modelValidationError);
            }
        }

        if (command.CategoryId != agent.CategoryId &&
            await CategoryErrorAsync(command.TenantId, command.CategoryId, cancellationToken) is { } categoryError)
            return Result<AgentResponse>.Failure(categoryError);
        // An agent keeps tools the tenant no longer offers (they are left out of its runs) but cannot gain them.
        if (command.Functions is not null && DisallowedFunction(command.Functions,
                await AllowedFunctionsAsync(command.TenantId, cancellationToken), SelectedFunctions(agent)) is { } functionError)
            return Result<AgentResponse>.Failure(functionError);

        // Checked before anything is saved: a refused pack selection leaves the agent unchanged.
        if (await ontologyScope.ApplyAsync(agent, command.Ontology, command.ActorUserId, cancellationToken) is { } scopeError)
            return Result<AgentResponse>.Failure(scopeError);

        await using var transaction = command.DeploymentModels is null
            ? null
            : await unitOfWork.BeginTransactionAsync(cancellationToken);

        if (command.DeploymentModels is not null)
        {
            foreach (var deploymentModel in agent.DeploymentModels)
            {
                deploymentModel.IsDefault = false;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        agent.Name = command.Name.Trim();
        agent.Description = command.Description?.Trim();
        agent.CategoryId = command.CategoryId;
        agent.Instructions = command.Instructions?.Trim();
        agent.Metadata = command.Metadata;
        if (command.SessionSetup is not null) agent.SessionSetup = Sessions.AgentSessionSetupJson.Write(command.SessionSetup);
        if (command.Visibility is { } visibility)
            agent.Visibility = visibility;
        agent.UpdatedAt = DateTime.UtcNow;
        // Agents run from their prompt (Responses API, no saved Foundry agent), so saving makes one ready. Provisioning and
        // Failed only remain on rows saved before 2026-11-17 and move to Ready here.
        if (agent.Status is AgentStatus.Draft or AgentStatus.Provisioning or AgentStatus.Failed)
            agent.Status = AgentStatus.Ready;
        SetConfiguration(agent, command.TenantId, command.DeploymentModels, agent.UpdatedAt);
        if (command.Functions is not null) SetFunctions(agent, command.Functions, agent.UpdatedAt);
        if (command.DeploymentModels is not null)
        {
            var defaultModel = agent.DeploymentModels.Single(model => model.IsEnabled && model.IsDefault);
            var binding = agent.ProviderBindings.FirstOrDefault(binding =>
                binding.IsActive && string.Equals(binding.Provider, AgentProviderNames.MicrosoftFoundry, StringComparison.Ordinal));
            if (binding is not null)
            {
                binding.ModelDeploymentName = defaultModel.AiModelDeployment.DeploymentName;
                binding.UpdatedAt = agent.UpdatedAt;
            }
        }
        agentRepository.Update(agent);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        var persistedAgent = await agentRepository.GetByIdForTenantAsync(
            agent.Id,
            command.TenantId,
            cancellationToken);
        return Result<AgentResponse>.Success(Map(persistedAgent ?? agent));
    }

    public async Task<Result> ArchiveAsync(
        ArchiveAgentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await archiveValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result.Failure(AgentValidation.Error(validation));
        }

        var agent = await agentRepository.GetByIdForTenantAsync(
            command.Id, command.TenantId, cancellationToken);
        if (agent is null)
        {
            return Result.Failure(AgentErrors.NotFound);
        }

        agent.Status = AgentStatus.Archived;
        agent.IsPublished = false;
        agent.ArchivedAt = DateTime.UtcNow;
        agent.UpdatedAt = agent.ArchivedAt.Value;
        agentRepository.Update(agent);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<AgentResponse>> RestoreAsync(
        Guid id, Guid tenantId, CancellationToken cancellationToken)
    {
        var agent = await agentRepository.GetByIdForTenantAsync(id, tenantId, cancellationToken);
        if (agent is null) return Result<AgentResponse>.Failure(AgentErrors.NotFound);
        if (agent.DeletionStartedAt.HasValue)
            return Result<AgentResponse>.Failure(AgentErrors.DeletionStarted);
        if (agent.Status != AgentStatus.Archived)
            return Result<AgentResponse>.Failure(AgentErrors.InvalidState);

        agent.Status = AgentStatus.Ready;
        agent.IsPublished = false;
        agent.ArchivedAt = null;
        agent.UpdatedAt = DateTime.UtcNow;
        agentRepository.Update(agent);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AgentResponse>.Success(Map(agent));
    }

    public async Task<Result<AgentResponse>> PublishAsync(
        PublishAgentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await publishValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AgentResponse>.Failure(AgentValidation.Error(validation));
        }

        var agent = await agentRepository.GetByIdForTenantAsync(
            command.Id, command.TenantId, cancellationToken);
        if (agent is null)
        {
            return Result<AgentResponse>.Failure(AgentErrors.NotFound);
        }

        if (agent.Status == AgentStatus.Archived)
        {
            return Result<AgentResponse>.Failure(AgentErrors.InvalidState);
        }

        if (agent.DeploymentModels.Count(model => model.IsEnabled && model.IsDefault) != 1)
        {
            return Result<AgentResponse>.Failure(AgentErrors.DefaultModelRequired);
        }

        agent.Status = AgentStatus.Published;
        agent.IsPublished = true;
        agent.PublishedAt = DateTime.UtcNow;
        agent.UpdatedAt = agent.PublishedAt.Value;
        agentRepository.Update(agent);
        // Each publish freezes the agent's behavior as a new version; new sessions pin it (Phase 16).
        if (versions is not null)
        {
            var latest = await versions.GetLatestAsync(agent.TenantId, agent.Id, cancellationToken);
            versions.Add(new AgentVersionEntity
            {
                TenantId = agent.TenantId,
                AgentId = agent.Id,
                Number = (latest?.Number ?? 0) + 1,
                Snapshot = Sessions.AgentVersions.Write(Sessions.AgentVersions.Capture(agent)),
                PublishedByUserId = command.ActorUserId,
                PublishedAt = agent.PublishedAt.Value
            });
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AgentResponse>.Success(Map(agent));
    }

    private static void SetConfiguration(
        AgentEntity agent,
        Guid tenantId,
        IReadOnlyList<AgentDeploymentModelRequest>? deploymentModels,
        DateTime now)
    {
        if (deploymentModels is not null)
        {
            var selectedDeploymentIds = deploymentModels
                .Select(model => model.AiModelDeploymentId)
                .ToHashSet();

            foreach (var existingModel in agent.DeploymentModels)
            {
                existingModel.IsEnabled = selectedDeploymentIds.Contains(existingModel.AiModelDeploymentId);
                existingModel.IsDefault = false;
                existingModel.UpdatedAt = now;
            }

            foreach (var selection in deploymentModels)
            {
                var selectedModel = agent.DeploymentModels.FirstOrDefault(
                    model => model.AiModelDeploymentId == selection.AiModelDeploymentId);
                if (selectedModel is null)
                {
                    selectedModel = new AgentDeploymentModelEntity
                    {
                        TenantId = tenantId,
                        AgentId = agent.Id,
                        CreatedAt = now
                    };
                    agent.DeploymentModels.Add(selectedModel);
                }

                selectedModel.AiModelDeploymentId = selection.AiModelDeploymentId;
                selectedModel.IsDefault = selection.IsDefault;
                selectedModel.IsEnabled = true;
                selectedModel.Temperature = selection.Temperature;
                selectedModel.MaxTokens = selection.MaxTokens;
                selectedModel.UpdatedAt = now;
            }
        }

    }

    private async Task<AppError?> ValidateDeploymentModelsAsync(
        IReadOnlyList<AgentDeploymentModelRequest> deploymentModels,
        CancellationToken cancellationToken)
    {
        if (deploymentModels.Count == 0 ||
            deploymentModels.Select(model => model.AiModelDeploymentId).Distinct().Count() != deploymentModels.Count ||
            deploymentModels.Count(model => model.IsDefault) != 1)
        {
            return AgentErrors.DefaultModelRequired;
        }

        foreach (var selectedModel in deploymentModels)
        {
            var modelDeployment = await modelDeploymentRepository.GetByIdAsync(
                selectedModel.AiModelDeploymentId,
                cancellationToken);
            if (modelDeployment is null)
            {
                return AgentErrors.ModelDeploymentNotFound;
            }
            if (!modelDeployment.IsEnabled)
                return AgentErrors.ModelDeploymentDisabled;
            if (modelDeployment.Type != AiModelType.Chat)
                return AgentErrors.ChatModelRequired;
            if (string.IsNullOrWhiteSpace(modelDeployment.DeploymentName))
                return AgentErrors.ModelDeploymentNameRequired;
            if (!modelDeployment.IsVisibleToAdmins)
                return AgentErrors.ModelDeploymentNotVisible;
            if (selectedModel.Temperature is not null && !AiModelCapabilities.SupportsTemperature(modelDeployment))
                return AgentErrors.TemperatureNotSupported;
        }

        return null;
    }

    // Replaces the agent's LumoraOntology function selection; names are validated before this point.
    private static void SetFunctions(AgentEntity agent, IReadOnlyList<string> functions, DateTime now)
    {
        agent.OntologyFunctions.RemoveAll(existing => !functions.Contains(existing.FunctionApiName, StringComparer.Ordinal));
        foreach (var name in functions.Where(name => agent.OntologyFunctions.All(existing => existing.FunctionApiName != name)))
            agent.OntologyFunctions.Add(new AgentOntologyFunctionEntity
            {
                TenantId = agent.TenantId,
                AgentId = agent.Id,
                FunctionApiName = name,
                CreatedAt = now
            });
    }

    internal static IReadOnlyList<string> SelectedFunctions(AgentEntity agent) =>
        OntologyFunctionApiNames.All
            .Where(name => agent.OntologyFunctions.Any(function => function.FunctionApiName == name))
            .ToArray();

    private async Task<AppError?> CategoryErrorAsync(Guid tenantId, Guid? categoryId, CancellationToken cancellationToken) =>
        categoryId is Guid id && tenantAgentSettings is not null &&
        !await tenantAgentSettings.CategoryExistsAsync(tenantId, id, cancellationToken)
            ? AgentErrors.CategoryNotFound
            : null;

    private async Task<IReadOnlyList<string>?> AllowedFunctionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        tenantAgentSettings is null ? null : await tenantAgentSettings.GetAllowedFunctionsAsync(tenantId, cancellationToken);

    internal static AppError? DisallowedFunction(IReadOnlyList<string> functions, IReadOnlyList<string>? allowed,
        IReadOnlyList<string> alreadySelected) =>
        allowed is not null && functions.Any(name => !allowed.Contains(name) && !alreadySelected.Contains(name))
            ? AgentErrors.FunctionNotAllowed
            : null;

    private static AgentOntologyScopeResponse? ToOntology(AgentEntity agent)
    {
        var packs = agent.Ontologies.Where(item => item.Pack is not null)
            .OrderBy(item => item.Position).ThenBy(item => item.PackId)
            .Select(item => new AgentOntologyResponse(item.PackId, item.Pack!.ApiName, item.Pack.DisplayName,
                item.VersionId, item.Version?.Number, item.ActionTypes))
            .ToArray();
        return packs.Length == 0 ? null : new AgentOntologyScopeResponse(packs);
    }

    internal static AgentResponse Map(AgentEntity agent) => new(
        agent.Id,
        agent.TenantId,
        agent.Name,
        agent.Description,
        agent.CategoryId,
        agent.Instructions,
        agent.Status,
        agent.IsPublished,
        agent.PublishedAt,
        agent.CreatedByUserId,
        agent.CreatedAt,
        agent.UpdatedAt,
        agent.ArchivedAt,
        agent.Metadata,
        agent.DeploymentModels.Select(model => new AgentDeploymentModelResponse(
            model.Id,
            model.AiModelDeploymentId,
            model.AiModelDeployment?.DisplayName ?? string.Empty,
            model.AiModelDeployment?.ModelName ?? string.Empty,
            model.AiModelDeployment?.DeploymentName ?? string.Empty,
            model.AiModelDeployment?.Type ?? AiModelType.Chat,
            model.IsDefault,
            model.IsEnabled,
            model.Temperature,
            model.MaxTokens,
            model.Metadata)).ToArray(),
        agent.ProviderBindings.Select(binding => new AgentProviderBindingResponse(
            binding.Id,
            binding.AgentId,
            binding.Provider,
            binding.ProviderAgentId,
            binding.ProviderAgentName,
            binding.ProviderAgentVersion,
            binding.ProviderProjectId,
            binding.ProviderProjectName,
            binding.ProviderEndpoint,
            binding.ProviderVectorStoreId,
            binding.ModelDeploymentName,
            binding.RuntimeType,
            binding.InteractionMode,
            binding.Status,
            binding.IsActive,
            AgentVoicePrices.Of(binding))).ToArray(),
        agent.Visibility,
        Functions: SelectedFunctions(agent),
        SessionSetup: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup),
        Ontology: ToOntology(agent),
        CategoryName: agent.Category is { } category && category.Id == agent.CategoryId ? category.Name : null);
}