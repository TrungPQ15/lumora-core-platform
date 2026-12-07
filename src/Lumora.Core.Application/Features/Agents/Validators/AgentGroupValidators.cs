using Lumora.Core.Application.Common;
using FluentValidation;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class SaveAgentGroupRequestValidator : AbstractValidator<SaveAgentGroupRequest>
{
    public const int MinMembers = 2;
    public const int MaxMembers = 8;

    public SaveAgentGroupRequestValidator()
    {
        RuleFor(request => request.Name).Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 120)
            .WithMessage("Group name must be 1-120 characters.")
            .WithErrorCode("AGENT_GROUP_NAME_INVALID");
        RuleFor(request => request.Description).MaximumLength(1000);
        RuleFor(request => request.CoordinatorAgentId).NotEqual(Guid.Empty);
        RuleFor(request => request.Members).NotNull()
            .Must(members => members is { Count: >= MinMembers and <= MaxMembers })
            .WithMessage($"A group needs {MinMembers}-{MaxMembers} agents.")
            .WithErrorCode("AGENT_GROUP_MEMBER_COUNT_INVALID")
            .WithValues(("min", MinMembers), ("max", MaxMembers))
            .Must(members => members is null || members.Select(member => member.AgentId).Distinct().Count() == members.Count)
            .WithMessage("Each agent can join a group only once.")
            .WithErrorCode("AGENT_GROUP_MEMBER_DUPLICATE");
        RuleForEach(request => request.Members).ChildRules(member =>
            member.RuleFor(item => item.AgentId).NotEqual(Guid.Empty));
    }
}

public sealed class SendAgentGroupMessageRequestValidator : AbstractValidator<SendAgentGroupMessageRequest>
{
    public SendAgentGroupMessageRequestValidator()
    {
        RuleFor(request => request.ConversationId).NotEqual(Guid.Empty);
        RuleFor(request => request.TargetAgentId).NotEqual(Guid.Empty);
        RuleFor(request => request.ClientRequestId).NotEqual(Guid.Empty);
        RuleFor(request => request.AttachmentIds).Must(ids => ids is null ||
                (ChatAttachmentRules.IsValidSelection(ids) && ids.All(id => id != Guid.Empty)))
            .WithMessage($"Attach at most {ChatAttachmentRules.MaxPerMessage} distinct files.")
            .WithErrorCode("AGENT_GROUP_TOO_MANY_ATTACHMENTS")
            .WithValues(("max", ChatAttachmentRules.MaxPerMessage));
        RuleFor(request => request.Message).Must(message => !string.IsNullOrWhiteSpace(message) && message.Length <= 10_000)
            .WithMessage("Message must be 1-10000 characters.")
            .WithErrorCode("AGENT_GROUP_MESSAGE_INVALID");
    }
}
