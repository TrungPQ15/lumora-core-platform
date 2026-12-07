using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Commands;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class UploadAgentKnowledgeFileCommandValidator
    : AbstractValidator<UploadAgentKnowledgeFileCommand>
{
    public UploadAgentKnowledgeFileCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.AgentId).NotEmpty();
        RuleFor(command => command.UploadedByUserId).NotEmpty();
        RuleFor(command => command.FileName).NotEmpty().MaximumLength(255);
        RuleFor(command => command.ContentType)
            .NotEmpty()
            .Must(KnowledgeFileContentTypes.Allowed.Contains)
            .WithMessage("The content type is not supported.")
            .WithErrorCode("AGENT_KNOWLEDGE_CONTENT_TYPE_UNSUPPORTED");
        RuleFor(command => command.SizeInBytes).GreaterThan(0);
        RuleFor(command => command.Content).NotNull();
        RuleFor(command => command.ChecksumSha256)
            .Matches("^[A-Fa-f0-9]{64}$")
            .When(command => command.ChecksumSha256 is not null);
    }
}