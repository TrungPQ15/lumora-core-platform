using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using FluentValidation;
using Lumora.Core.Application.Features.Agents.Services;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class SendAgentChatMessageCommandValidator : AbstractValidator<SendAgentChatMessageCommand>
{
    public SendAgentChatMessageCommandValidator()
    {
        RuleFor(command => command.AiModelDeploymentId).NotEqual(Guid.Empty);
        RuleFor(command => command.AttachmentIds).Must(ids => ids is null ||
            (ChatAttachmentRules.IsValidSelection(ids) && ids.All(id => id != Guid.Empty)));
        // A continuation after a proposal decision or an automation's event carries no message; every other message needs text.
        RuleFor(command => command.Message)
            .NotEmpty()
            .When(command => command.ContinueAfterProposalId is null && command.SessionEvent is null)
            .MaximumLength(10_000);
        RuleFor(command => command.SessionEvent).MaximumLength(500);
        // Phase 19: one decision per waiting call, at most ten.
        RuleFor(command => command.Approvals).Must(approvals => approvals is null ||
            (approvals.Count is > 0 and <= 10 && approvals.All(item => !string.IsNullOrWhiteSpace(item.RequestId) && item.RequestId.Length <= 200) &&
             approvals.Select(item => item.RequestId).Distinct(StringComparer.Ordinal).Count() == approvals.Count))
            .WithMessage("Decide each waiting tool call once.")
            .WithErrorCode("AGENT_CHAT_APPROVALS_DUPLICATE");
        // As many answers as the agent's form may ask (Ontology.Functions.ClarificationQuestionTypes.MaxFields).
        RuleFor(command => command.Answers).Must(answers => answers is null ||
            (answers.Count <= Ontology.Functions.ClarificationQuestionTypes.MaxFields && answers.All(item =>
                item.Key.Length is > 0 and <= 40 && item.Value.Length <= Ontology.Functions.ClarificationQuestionTypes.MaxAnswerLength)))
            .WithMessage($"Answer at most {Ontology.Functions.ClarificationQuestionTypes.MaxFields} questions, each in at most " +
                $"{Ontology.Functions.ClarificationQuestionTypes.MaxAnswerLength} characters.")
            .WithErrorCode("AGENT_CHAT_ANSWERS_INVALID")
            .WithValues(("maxFields", Ontology.Functions.ClarificationQuestionTypes.MaxFields), ("maxLength", Ontology.Functions.ClarificationQuestionTypes.MaxAnswerLength));
    }
}