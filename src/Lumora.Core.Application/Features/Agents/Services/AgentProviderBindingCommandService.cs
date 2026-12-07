using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentProviderBindingCommandService(
    IAgentRepository agentRepository,
    IAgentProviderBindingRepository bindingRepository,
    IAgentKnowledgeStoreProvisioningService provisioningService,
    IAuditLogWriter auditLogWriter,
    IUnitOfWork unitOfWork,
    IValidator<ProvisionAgentCommand> validator) : IAgentProviderBindingCommandService
{
    public async Task<Result<AgentProviderBindingResponse>> ProvisionAsync(
        ProvisionAgentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentValidation.Error(validation));
        }

        if (!string.Equals(command.Provider, AgentProviderNames.MicrosoftFoundry, StringComparison.Ordinal))
        {
            return Result<AgentProviderBindingResponse>.Failure(
                AgentProviderProvisioningErrors.UnsupportedProvider);
        }

        var agent = await agentRepository.GetByIdForTenantAsync(
            command.AgentId,
            command.TenantId,
            cancellationToken);
        if (agent is null)
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.NotFound);
        }

        if (agent.Status == AgentStatus.Archived)
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.InvalidState);
        }

        // The binding only records a model name; the vector store does not depend on it. Prefer the default model,
        // and fall back to another usable chat model of the agent when an admin disabled the default one.
        var usable = agent.DeploymentModels
            .Where(model => model.IsEnabled && model.AiModelDeployment is { IsEnabled: true, Type: AiModelType.Chat, IsVisibleToAdmins: true } deployment &&
                !string.IsNullOrWhiteSpace(deployment.DeploymentName))
            .OrderByDescending(model => model.IsDefault)
            .Select(model => model.AiModelDeployment)
            .FirstOrDefault();
        var defaultDeploymentModels = agent.DeploymentModels
            .Where(model => model.IsEnabled && model.IsDefault)
            .ToArray();
        if (usable is null && (defaultDeploymentModels.Length != 1 ||
            defaultDeploymentModels[0].AiModelDeployment is null))
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.DefaultModelRequired);
        }

        var modelDeployment = usable ?? defaultDeploymentModels[0].AiModelDeployment;
        if (!modelDeployment.IsEnabled)
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.ModelDeploymentDisabled);
        }

        if (modelDeployment.Type != AiModelType.Chat)
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.ChatModelRequired);
        }

        if (!modelDeployment.IsVisibleToAdmins)
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.ModelDeploymentNotVisible);
        }

        if (string.IsNullOrWhiteSpace(modelDeployment.DeploymentName))
        {
            return Result<AgentProviderBindingResponse>.Failure(AgentErrors.ModelDeploymentNameRequired);
        }

        var (result, vectorStoreCreated) = await EnsureBindingAsync(
            agent, modelDeployment.DeploymentName, command.EnableFileSearch,
            command.InteractionMode, command.ProviderAgentName, command.ProviderAgentVersion, command.VoicePrices,
            cancellationToken);
        await WriteAuditAsync(
            agent.TenantId,
            agent.Id,
            result.IsSuccess
                ? AuditActions.AgentProviderProvisioningSucceeded
                : AuditActions.AgentProviderProvisioningFailed,
            result.IsSuccess ? AuditOutcome.Succeeded : AuditOutcome.Failed,
            CreateAuditMetadata(modelDeployment.DeploymentName, vectorStoreCreated),
            cancellationToken);
        return result;
    }

    // The agent definition lives in Lumora; the binding only tracks provider resources such as the vector store.
    private async Task<(Result<AgentProviderBindingResponse> Result, bool VectorStoreCreated)> EnsureBindingAsync(
        AgentEntity agent,
        string modelDeploymentName,
        bool enableFileSearch,
        AgentInteractionMode? interactionMode,
        string? providerAgentName,
        string? providerAgentVersion,
        AgentVoicePrices? voicePrices,
        CancellationToken cancellationToken)
    {
        const string provider = AgentProviderNames.MicrosoftFoundry;
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Row lock serializes concurrent first knowledge uploads so they share one vector store.
        var binding = await bindingRepository.GetActiveForUpdateAsync(
            agent.Id, agent.TenantId, provider, cancellationToken);
        var now = DateTime.UtcNow;
        var isNew = binding is null;
        binding ??= new AgentProviderBindingEntity
        {
            TenantId = agent.TenantId,
            AgentId = agent.Id,
            Provider = provider,
            CreatedAt = now
        };

        var createVectorStore = enableFileSearch && string.IsNullOrWhiteSpace(binding.ProviderVectorStoreId);
        if (createVectorStore)
        {
            Result<AgentKnowledgeStoreProvisioningResult> providerResult;
            try
            {
                providerResult = await provisioningService.ProvisionKnowledgeStoreAsync(
                    new AgentKnowledgeStoreProvisioningRequest(agent.Id, provider),
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                providerResult = Result<AgentKnowledgeStoreProvisioningResult>.Failure(
                    AgentProviderProvisioningErrors.ProvisioningFailed);
            }

            if (!providerResult.IsSuccess || providerResult.Value is null ||
                string.IsNullOrWhiteSpace(providerResult.Value.ProviderVectorStoreId) ||
                !string.Equals(providerResult.Value.Provider, provider, StringComparison.Ordinal))
            {
                return (Result<AgentProviderBindingResponse>.Failure(
                    providerResult.Error ?? AgentProviderProvisioningErrors.ProvisioningFailed), false);
            }

            binding.ProviderVectorStoreId = providerResult.Value.ProviderVectorStoreId;
        }

        binding.ModelDeploymentName = modelDeploymentName;
        binding.RuntimeType = AgentRuntimeType.Prompt;
        if (interactionMode is { } configuredInteractionMode)
        {
            binding.InteractionMode = configuredInteractionMode;
            binding.ProviderAgentName = configuredInteractionMode == AgentInteractionMode.Voice
                ? providerAgentName?.Trim()
                : null;
            binding.ProviderAgentVersion = configuredInteractionMode == AgentInteractionMode.Voice
                ? providerAgentVersion?.Trim()
                : null;
            // A voice agent keeps its own prices; switching to text clears them.
            var prices = configuredInteractionMode == AgentInteractionMode.Voice ? voicePrices : null;
            binding.VoiceTextInputUsdPerMillionTokens = prices?.TextInput;
            binding.VoiceCachedInputUsdPerMillionTokens = prices?.CachedInput;
            binding.VoiceTextOutputUsdPerMillionTokens = prices?.TextOutput;
            binding.VoiceAudioInputUsdPerMillionTokens = prices?.AudioInput;
            binding.VoiceAudioOutputUsdPerMillionTokens = prices?.AudioOutput;
        }
        binding.Status = AgentProviderBindingStatus.Ready;
        binding.IsActive = true;
        binding.UpdatedAt = now;
        if (isNew)
            await bindingRepository.AddAsync(binding, cancellationToken);
        else
            bindingRepository.Update(binding);

        // Legacy statuses (rows from before 2026-11-17) move to Ready, as on save.
        if (agent.Status is AgentStatus.Draft or AgentStatus.Provisioning or AgentStatus.Failed)
        {
            agent.Status = AgentStatus.Ready;
            agent.UpdatedAt = now;
            agentRepository.Update(agent);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (Result<AgentProviderBindingResponse>.Success(Map(binding)), createVectorStore);
    }

    private async Task WriteAuditAsync(
        Guid tenantId,
        Guid agentId,
        string action,
        AuditOutcome outcome,
        JsonDocument metadata,
        CancellationToken cancellationToken)
    {
        try
        {
            await auditLogWriter.WriteAsync(
                new AuditLogEntry(
                    tenantId,
                    null,
                    action,
                    nameof(AgentEntity),
                    agentId,
                    outcome,
                    null,
                    null,
                    null,
                    metadata),
                cancellationToken);
        }
        catch
        {
        }
    }

    private static JsonDocument CreateAuditMetadata(
        string modelDeploymentName,
        bool vectorStoreCreated) =>
        JsonSerializer.SerializeToDocument(new
        {
            provider = AgentProviderNames.MicrosoftFoundry,
            modelDeploymentName,
            vectorStoreCreated
        });

    private static AgentProviderBindingResponse Map(AgentProviderBindingEntity binding) => new(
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
        AgentVoicePrices.Of(binding));
}