using Lumora.Core.Application.Common;
using FluentValidation;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Domain.Features.HelpCenter;

namespace Lumora.Core.Application.Features.HelpCenter.Validators;

public sealed class SaveHelpArticleValidator : AbstractValidator<SaveHelpArticleRequest>
{
    public SaveHelpArticleValidator()
    {
        RuleFor(value => value.Category).IsInEnum();
        RuleFor(value => value.Slug).Must(HelpCenterRules.IsValidSlug)
            .MaximumLength(HelpCenterRules.MaximumSlugLength)
            .WithMessage("Use lowercase letters, digits and single hyphens for the address.")
            .WithErrorCode("HELP_ARTICLE_SLUG_INVALID");
        RuleFor(value => value.Title).Must(value => Localized(value, HelpCenterRules.MaximumTitleLength))
            .WithMessage($"Titles are up to {HelpCenterRules.MaximumTitleLength} characters per language.")
            .WithErrorCode("HELP_ARTICLE_TITLE_TOO_LONG")
            .WithValues(("max", HelpCenterRules.MaximumTitleLength));
        RuleFor(value => value.Summary).Must(value => Localized(value, HelpCenterRules.MaximumSummaryLength))
            .WithMessage($"Summaries are up to {HelpCenterRules.MaximumSummaryLength} characters per language.")
            .WithErrorCode("HELP_ARTICLE_SUMMARY_TOO_LONG")
            .WithValues(("max", HelpCenterRules.MaximumSummaryLength));
        RuleFor(value => value.Body).Must(value => Localized(value, HelpCenterRules.MaximumBodyLength))
            .WithMessage($"Bodies are up to {HelpCenterRules.MaximumBodyLength} characters per language.")
            .WithErrorCode("HELP_ARTICLE_BODY_TOO_LONG")
            .WithValues(("max", HelpCenterRules.MaximumBodyLength));
        RuleFor(value => value)
            .Must(value => new[] { "en", "vi" }.Any(locale =>
                Has(value.Title, locale) && Has(value.Body, locale)))
            .WithMessage("Write at least the English or Vietnamese title and body.")
            .WithErrorCode("HELP_ARTICLE_CONTENT_REQUIRED");
        RuleFor(value => value.SortOrder).InclusiveBetween(0, 10_000);
        RuleFor(value => value.Version).InclusiveBetween(0, int.MaxValue - 1);
    }

    private static bool Has(IReadOnlyDictionary<string, string>? values, string locale) =>
        values?.TryGetValue(locale, out var text) == true && !string.IsNullOrWhiteSpace(text);

    private static bool Localized(IReadOnlyDictionary<string, string>? values, int maxLength) =>
        values is null || values.All(pair => HelpCenterRules.Locales.Contains(pair.Key) &&
            (pair.Value?.Length ?? 0) <= maxLength && pair.Value?.Contains('\0') != true);
}

public sealed class CreateSupportTicketValidator : AbstractValidator<CreateSupportTicketRequest>
{
    public CreateSupportTicketValidator()
    {
        RuleFor(value => value.Subject).Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Add a subject.")
            .WithErrorCode("SUPPORT_SUBJECT_REQUIRED")
            .MaximumLength(HelpCenterRules.MaximumSubjectLength)
            .Must(value => value is null || !value.Contains('\0'));
        RuleFor(value => value.Category).IsInEnum();
        RuleFor(value => value.Body).Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Describe what you need help with.")
            .WithErrorCode("SUPPORT_BODY_REQUIRED")
            .MaximumLength(HelpCenterRules.MaximumMessageLength)
            .Must(value => value is null || !value.Contains('\0'));
    }
}

public sealed class SupportTicketMessageValidator : AbstractValidator<SupportTicketMessageRequest>
{
    public SupportTicketMessageValidator() =>
        RuleFor(value => value.Body).Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Write a message.")
            .WithErrorCode("SUPPORT_MESSAGE_REQUIRED")
            .MaximumLength(HelpCenterRules.MaximumMessageLength)
            .Must(value => value is null || !value.Contains('\0'));
}

public sealed class SupportTicketListQueryValidator : AbstractValidator<SupportTicketListQuery>
{
    public SupportTicketListQueryValidator()
    {
        RuleFor(value => value.Status).IsInEnum().When(value => value.Status is not null);
        RuleFor(value => value.Page).InclusiveBetween(1, 10_000);
        RuleFor(value => value.PageSize).InclusiveBetween(1, 50);
    }
}
