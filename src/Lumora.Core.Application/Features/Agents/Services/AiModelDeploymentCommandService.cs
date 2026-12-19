using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AiModelDeploymentCommandService(
    IAiModelDeploymentRepository modelDeploymentRepository,
    IUnitOfWork unitOfWork,
    IValidator<CreateAiModelDeploymentCommand> createValidator,
    IValidator<UpdateAiModelDeploymentCommand> updateValidator,
    IValidator<EnableAiModelDeploymentCommand> enableValidator,
    IValidator<DisableAiModelDeploymentCommand> disableValidator) : IAiModelDeploymentCommandService
{
    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var deployment = await modelDeploymentRepository.GetByIdAsync(id, cancellationToken);
        if (deployment is null) return Result.Failure(AiModelDeploymentErrors.NotFound);
        if (deployment.IsEnabled) return Result.Failure(AiModelDeploymentErrors.DisableBeforeDelete);
        if (await modelDeploymentRepository.IsInUseAsync(id, cancellationToken))
            return Result.Failure(AiModelDeploymentErrors.InUse);
        return await modelDeploymentRepository.TryDeleteUnusedAsync(id, cancellationToken)
            ? Result.Success()
            : Result.Failure(AiModelDeploymentErrors.InUse);
    }

    public async Task<Result<AiModelDeploymentResponse>> CreateAsync(
        CreateAiModelDeploymentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await createValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AiModelDeploymentResponse>.Failure(AgentValidation.Error(validation));
        }

        var deploymentName = command.DeploymentName.Trim();
        if (await modelDeploymentRepository.ExistsByDeploymentNameAsync(
                deploymentName,
                null,
                cancellationToken))
        {
            return Result<AiModelDeploymentResponse>.Failure(
                AiModelDeploymentErrors.DuplicateDeploymentName);
        }

        var now = DateTime.UtcNow;
        var deployment = new AiModelDeploymentEntity
        {
            DisplayName = command.DisplayName.Trim(),
            Type = command.Type,
            ModelName = command.ModelName.Trim(),
            DeploymentName = deploymentName,
            IsDefault = command.IsDefault,
            IsEnabled = command.IsEnabled,
            IsVisibleToAdmins = command.IsVisibleToAdmins,
            Metadata = command.Metadata,
            ReasoningEffort = command.ReasoningEffort,
            InputUsdPerMillionTokens = command.InputUsdPerMillionTokens,
            CachedInputUsdPerMillionTokens = command.CachedInputUsdPerMillionTokens,
            CacheWriteUsdPerMillionTokens = command.CacheWriteUsdPerMillionTokens,
            AudioInputUsdPerMillionTokens = command.AudioInputUsdPerMillionTokens,
            AudioOutputUsdPerMillionTokens = command.AudioOutputUsdPerMillionTokens,
            OutputUsdPerMillionTokens = command.OutputUsdPerMillionTokens,
            CreatedAt = now,
            UpdatedAt = now
        };

        await modelDeploymentRepository.AddAsync(deployment, cancellationToken);
        await ClearOtherDefaultsAsync(deployment, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AiModelDeploymentResponse>.Success(AiModelDeploymentMapper.Map(deployment));
    }

    public async Task<Result<AiModelDeploymentResponse>> UpdateAsync(
        UpdateAiModelDeploymentCommand command,
        CancellationToken cancellationToken)
    {
        var validation = await updateValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AiModelDeploymentResponse>.Failure(AgentValidation.Error(validation));
        }

        var deployment = await modelDeploymentRepository.GetByIdAsync(
            command.Id,
            cancellationToken);
        if (deployment is null)
        {
            return Result<AiModelDeploymentResponse>.Failure(AiModelDeploymentErrors.NotFound);
        }

        var deploymentName = command.DeploymentName.Trim();
        if (await modelDeploymentRepository.ExistsByDeploymentNameAsync(
                deploymentName,
                command.Id,
                cancellationToken))
        {
            return Result<AiModelDeploymentResponse>.Failure(
                AiModelDeploymentErrors.DuplicateDeploymentName);
        }

        deployment.DisplayName = command.DisplayName.Trim();
        deployment.Type = command.Type;
        deployment.ModelName = command.ModelName.Trim();
        deployment.DeploymentName = deploymentName;
        deployment.IsDefault = command.IsDefault;
        deployment.IsVisibleToAdmins = command.IsVisibleToAdmins;
        deployment.Metadata = command.Metadata;
        deployment.ReasoningEffort = command.ReasoningEffort;
        deployment.InputUsdPerMillionTokens = command.InputUsdPerMillionTokens;
        deployment.CachedInputUsdPerMillionTokens = command.CachedInputUsdPerMillionTokens;
        deployment.CacheWriteUsdPerMillionTokens = command.CacheWriteUsdPerMillionTokens;
        deployment.AudioInputUsdPerMillionTokens = command.AudioInputUsdPerMillionTokens;
        deployment.AudioOutputUsdPerMillionTokens = command.AudioOutputUsdPerMillionTokens;
        deployment.OutputUsdPerMillionTokens = command.OutputUsdPerMillionTokens;
        deployment.UpdatedAt = DateTime.UtcNow;

        modelDeploymentRepository.Update(deployment);
        await ClearOtherDefaultsAsync(deployment, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AiModelDeploymentResponse>.Success(AiModelDeploymentMapper.Map(deployment));
    }

    public Task<Result<AiModelDeploymentResponse>> EnableAsync(
        EnableAiModelDeploymentCommand command,
        CancellationToken cancellationToken)
    {
        return SetEnabledAsync(command, true, cancellationToken);
    }

    public Task<Result<AiModelDeploymentResponse>> DisableAsync(
        DisableAiModelDeploymentCommand command,
        CancellationToken cancellationToken)
    {
        return SetEnabledAsync(command, false, cancellationToken);
    }

    private async Task<Result<AiModelDeploymentResponse>> SetEnabledAsync<TCommand>(
        TCommand command,
        bool isEnabled,
        CancellationToken cancellationToken)
        where TCommand : class
    {
        var validation = command switch
        {
            EnableAiModelDeploymentCommand enableCommand =>
                await enableValidator.ValidateAsync(enableCommand, cancellationToken),
            DisableAiModelDeploymentCommand disableCommand =>
                await disableValidator.ValidateAsync(disableCommand, cancellationToken),
            _ => throw new ArgumentException("Unsupported model deployment command.", nameof(command))
        };
        if (!validation.IsValid)
        {
            return Result<AiModelDeploymentResponse>.Failure(AgentValidation.Error(validation));
        }

        var deploymentId = command switch
        {
            EnableAiModelDeploymentCommand enableCommand => enableCommand.Id,
            DisableAiModelDeploymentCommand disableCommand => disableCommand.Id,
            _ => Guid.Empty
        };
        var deployment = await modelDeploymentRepository.GetByIdAsync(
            deploymentId,
            cancellationToken);
        if (deployment is null)
        {
            return Result<AiModelDeploymentResponse>.Failure(AiModelDeploymentErrors.NotFound);
        }

        deployment.IsEnabled = isEnabled;
        deployment.UpdatedAt = DateTime.UtcNow;
        modelDeploymentRepository.Update(deployment);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AiModelDeploymentResponse>.Success(AiModelDeploymentMapper.Map(deployment));
    }

    // One default per model type: marking a deployment as default unmarks the others of its type.
    private async Task ClearOtherDefaultsAsync(AiModelDeploymentEntity deployment, CancellationToken cancellationToken)
    {
        if (!deployment.IsDefault) return;
        foreach (var other in await modelDeploymentRepository.ListByTypeAsync(deployment.Type, false, cancellationToken))
        {
            if (other.Id == deployment.Id || !other.IsDefault) continue;
            other.IsDefault = false;
            other.UpdatedAt = DateTime.UtcNow;
            modelDeploymentRepository.Update(other);
        }
    }
}
