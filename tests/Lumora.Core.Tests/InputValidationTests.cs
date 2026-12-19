using System.Text.Json;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.Auth.Validators;
using Lumora.Core.Application.Features.Billing.Validators;
using Lumora.Core.Application.Features.Notifications.Contracts;
using Lumora.Core.Application.Features.Notifications.Validators;
using Lumora.Core.Application.Validators;
using Lumora.Core.Domain.Enums;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class InputValidationTests
{
    [Fact]
    public void Payment_failure_requires_a_failure_reason()
    {
        var validator = new CompletePaymentRequestValidator();

        var result = validator.Validate(new CompletePaymentRequest
        {
            Succeed = false
        });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(CompletePaymentRequest.FailureReason));
    }

    [Fact]
    public void Payment_completion_requires_a_status()
    {
        var validator = new CompletePaymentRequestValidator();

        var result = validator.Validate(new CompletePaymentRequest());

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(CompletePaymentRequest.Succeed));
    }

    [Fact]
    public void Notification_preferences_require_both_values()
    {
        var validator = new UpdateNotificationPreferencesRequestValidator();

        var result = validator.Validate(new UpdateNotificationPreferencesRequest(null, null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(UpdateNotificationPreferencesRequest.InAppEnabled));
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(UpdateNotificationPreferencesRequest.EmailEnabled));
    }

    [Fact]
    public void Agent_creation_requires_exactly_one_default_selected_model()
    {
        var validator = new CreateAgentCommandValidator();
        var command = new CreateAgentCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Agent",
            null,
            null,
            null,
            [
                new AgentDeploymentModelRequest(Guid.NewGuid(), IsDefault: false),
                new AgentDeploymentModelRequest(Guid.NewGuid(), IsDefault: false)
            ]);

        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(CreateAgentCommand.DeploymentModels));
    }

    [Fact]
    public void Agent_creation_rejects_duplicate_deployment_ids()
    {
        var validator = new CreateAgentCommandValidator();
        var deploymentId = Guid.NewGuid();
        var command = new CreateAgentCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Agent",
            null,
            null,
            null,
            [
                new AgentDeploymentModelRequest(deploymentId, IsDefault: true),
                new AgentDeploymentModelRequest(deploymentId, IsDefault: false)
            ]);

        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(CreateAgentCommand.DeploymentModels));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Agent_chat_requires_non_empty_message(string message)
    {
        var validator = new SendAgentChatMessageCommandValidator();
        var command = new SendAgentChatMessageCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            message);

        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.Message));
    }

    [Fact]
    public void Agent_chat_rejects_messages_over_the_input_limit()
    {
        var validator = new SendAgentChatMessageCommandValidator();
        var command = new SendAgentChatMessageCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            new string('a', 12_001));

        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.Message));
    }

    [Fact]
    public void Provisioning_rejects_unsupported_provider()
    {
        var validator = new ProvisionAgentCommandValidator();

        var result = validator.Validate(new ProvisionAgentCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "UnknownProvider"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(ProvisionAgentCommand.Provider));
    }

    [Fact]
    public void Voice_provisioning_requires_an_existing_provider_agent_name()
    {
        var validator = new ProvisionAgentCommandValidator();

        var result = validator.Validate(new ProvisionAgentCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            InteractionMode: AgentInteractionMode.Voice));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(ProvisionAgentCommand.ProviderAgentName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Model_deployment_requires_the_name_of_an_existing_foundry_deployment(string deploymentName)
    {
        var validator = new CreateAiModelDeploymentCommandValidator();
        var command = new CreateAiModelDeploymentCommand(
            DisplayName: "Chat",
            Type: AiModelType.Chat,
            ModelName: "gpt-4.1-mini",
            DeploymentName: deploymentName);

        var result = validator.Validate(command);

        var deploymentNameError = Assert.Single(
            result.Errors,
            error => error.PropertyName == nameof(command.DeploymentName));
        Assert.Equal(
            "DeploymentName is required and must be the exact name of an existing Microsoft Foundry deployment.",
            deploymentNameError.ErrorMessage);
    }

    [Fact]
    public void Metadata_is_optional_for_model_deployment_registration()
    {
        var validator = new CreateAiModelDeploymentCommandValidator();
        var command = new CreateAiModelDeploymentCommand(
            DisplayName: "Chat",
            Type: AiModelType.Chat,
            ModelName: "gpt-4.1-mini",
            DeploymentName: "gpt-4.1-mini",
            InputUsdPerMillionTokens: 0.4m,
            OutputUsdPerMillionTokens: 1.6m);

        var result = validator.Validate(command);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Model_deployment_metadata_rejects_secret_properties()
    {
        var validator = new CreateAiModelDeploymentCommandValidator();
        var command = new CreateAiModelDeploymentCommand(
            DisplayName: "Chat",
            Type: AiModelType.Chat,
            ModelName: "gpt-4.1-mini",
            DeploymentName: "gpt-4.1-mini",
            Metadata: JsonDocument.Parse("{\"apiKey\":\"secret\"}"));

        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.Metadata));
    }

    [Fact]
    public void Model_deployment_metadata_rejects_generic_key_properties()
    {
        var validator = new CreateAiModelDeploymentCommandValidator();
        var command = new CreateAiModelDeploymentCommand(
            DisplayName: "Chat",
            Type: AiModelType.Chat,
            ModelName: "gpt-4.1-mini",
            DeploymentName: "gpt-4.1-mini",
            Metadata: JsonDocument.Parse("{\"key\":\"secret\"}"));

        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(command.Metadata));
    }

    [Fact]
    public void Model_deployment_request_requires_type()
    {
        const string requestJson = "{\"displayName\":\"Chat\",\"modelName\":\"gpt-4.1-mini\",\"deploymentName\":\"gpt-4.1-mini\"}";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreateAiModelDeploymentRequest>(requestJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UpdateAiModelDeploymentRequest>(requestJson));
    }

    [Fact]
    public void Email_messages_require_a_live_six_digit_code()
    {
        var validator = new EmailVerificationCodeMessageValidator();

        var result = validator.Validate(new EmailVerificationCodeMessage(
            "user@example.com",
            "abc",
            DateTime.UtcNow.AddMinutes(-1)));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(EmailVerificationCodeMessage.Code));
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(EmailVerificationCodeMessage.ExpiresAt));
    }

    [Fact]
    public void Cursor_queries_reject_page_sizes_above_the_contract_limit()
    {
        var validator = new CursorQueryValidator();

        var result = validator.Validate(new CursorQuery { PageSize = 101 });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(CursorQuery.PageSize));
    }

    [Fact]
    public void Chat_deployments_need_input_and_output_prices_but_other_types_do_not()
    {
        var validator = new CreateAiModelDeploymentCommandValidator();
        var chat = validator.Validate(new CreateAiModelDeploymentCommand("Chat", AiModelType.Chat, "gpt-5.5", "gpt-5.5"));
        var embedding = validator.Validate(new CreateAiModelDeploymentCommand(
            "Embedding", AiModelType.Embedding, "text-embedding-3-small", "text-embedding-3-small"));

        Assert.Contains(chat.Errors, error => error.PropertyName == "InputUsdPerMillionTokens");
        Assert.Contains(chat.Errors, error => error.PropertyName == "OutputUsdPerMillionTokens");
        Assert.True(embedding.IsValid);
    }

    [Fact]
    public void Reasoning_effort_and_prices_follow_the_catalog_rules()
    {
        var validator = new UpdateAiModelDeploymentCommandValidator();
        UpdateAiModelDeploymentCommand Command(AiModelType type = AiModelType.Chat, AiReasoningEffort? effort = null,
            decimal input = 2.5m, decimal? cached = 0.25m, decimal output = 15m) =>
            new(Guid.NewGuid(), "GPT-5.5", type, "gpt-5.5", "gpt-5.5", ReasoningEffort: effort,
                InputUsdPerMillionTokens: input, CachedInputUsdPerMillionTokens: cached, OutputUsdPerMillionTokens: output);

        Assert.True(validator.Validate(Command(effort: AiReasoningEffort.Minimal)).IsValid);
        Assert.True(validator.Validate(Command(cached: null)).IsValid);
        Assert.False(validator.Validate(Command(AiModelType.Embedding, AiReasoningEffort.High)).IsValid);
        Assert.False(validator.Validate(Command(effort: (AiReasoningEffort)42)).IsValid);
        Assert.False(validator.Validate(Command(input: -1m)).IsValid);
        Assert.False(validator.Validate(Command(output: 10_001m)).IsValid);
        Assert.False(validator.Validate(Command(cached: 3m)).IsValid); // above the input price
        Assert.False(validator.Validate(Command(input: 0.123456789m)).IsValid); // more than 8 decimals
    }

    [Fact]
    public void Voice_models_need_text_and_audio_prices_and_may_set_a_reasoning_effort()
    {
        var validator = new CreateAiModelDeploymentCommandValidator();
        CreateAiModelDeploymentCommand Voice(decimal? audioInput = 32m, decimal? audioOutput = 64m, decimal? input = 4m) =>
            new("Voice", AiModelType.RealtimeAudio, "gpt-realtime-mini", "gpt-realtime-mini",
                ReasoningEffort: AiReasoningEffort.Low, InputUsdPerMillionTokens: input, OutputUsdPerMillionTokens: 16m,
                AudioInputUsdPerMillionTokens: audioInput, AudioOutputUsdPerMillionTokens: audioOutput);

        Assert.True(validator.Validate(Voice()).IsValid);
        Assert.Contains(validator.Validate(Voice(audioInput: null)).Errors,
            error => error.ErrorCode == "AI_MODEL_AUDIO_PRICE_REQUIRED");
        Assert.Contains(validator.Validate(Voice(audioOutput: null)).Errors,
            error => error.ErrorCode == "AI_MODEL_AUDIO_PRICE_REQUIRED");
        Assert.Contains(validator.Validate(Voice(input: null)).Errors,
            error => error.ErrorCode == "AI_MODEL_INPUT_PRICE_REQUIRED");
        Assert.False(validator.Validate(Voice(audioOutput: -1m)).IsValid);
    }
}
