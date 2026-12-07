using Lumora.Core.Application.Common;
using FluentValidation;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Tenants.Validators;

public sealed class CreateTenantRequestValidator : AbstractValidator<CreateTenantRequest>
{
    public const int MaxHostNames = 10;

    public CreateTenantRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(200);
        RuleFor(request => request.Slug)
            .NotEmpty()
            .MaximumLength(100)
            .Must(IsValidSlug)
            .WithMessage("Slug can contain letters, numbers, and single hyphens.")
            .WithErrorCode("TENANT_SLUG_INVALID");
        RuleFor(request => request.DisplayName).MaximumLength(200);
        RuleFor(request => request.Description).MaximumLength(2000);
        RuleFor(request => request.AccessMode).IsInEnum();
        RuleFor(request => request.PreferredLanguage)
            .Must(Lumora.Core.Application.Features.EmailTemplates.EmailTemplateCatalog.IsLanguage)
            .When(request => request.PreferredLanguage is not null)
            .WithMessage("Choose one of the supported languages.")
            .WithErrorCode("TENANT_LANGUAGE_INVALID");
        RuleFor(request => request.HostNames!)
            .Must(names => names.Count <= MaxHostNames)
            .WithMessage($"A tenant can start with at most {MaxHostNames} host names.")
            .WithErrorCode("TENANT_TOO_MANY_HOSTS")
            .WithValues(("max", MaxHostNames))
            .Must(names => names.All(CreateTenantDomainRequestValidator.IsValidHostName))
            .WithMessage("Each host name must be a valid domain or host.")
            .WithErrorCode("TENANT_HOST_INVALID")
            .Must(names => names.Where(CreateTenantDomainRequestValidator.IsValidHostName)
                .Select(TenantDomainEntity.NormalizeHostName).Distinct().Count() == names.Count)
            .WithMessage("Each host name can be listed once.")
            .WithErrorCode("TENANT_HOST_DUPLICATE")
            .When(request => request.HostNames is not null);
        RuleFor(request => request.PrimaryColor).Must(IsValidPrimaryColor)
            .WithMessage("PrimaryColor must be a six-digit hexadecimal color such as #35695F.")
            .WithErrorCode("TENANT_COLOR_INVALID");
    }

    internal static bool IsValidSlug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var slug = value.Trim();
        return slug[0] != '-' &&
            slug[^1] != '-' &&
            !slug.Contains("--", StringComparison.Ordinal) &&
            slug.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
    }

    internal static bool IsValidPrimaryColor(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        (value.Length == 7 && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit));
}

public sealed class UpdateTenantRequestValidator : AbstractValidator<UpdateTenantRequest>
{
    public UpdateTenantRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(200);
        RuleFor(request => request.Slug)
            .NotEmpty()
            .MaximumLength(100)
            .Must(CreateTenantRequestValidator.IsValidSlug)
            .WithMessage("Slug can contain letters, numbers, and single hyphens.")
            .WithErrorCode("TENANT_SLUG_INVALID");
        RuleFor(request => request.DisplayName).MaximumLength(200);
        RuleFor(request => request.Description).MaximumLength(2000);
        RuleFor(request => request.AccessMode).IsInEnum();
        RuleFor(request => request.PreferredLanguage)
            .Must(Lumora.Core.Application.Features.EmailTemplates.EmailTemplateCatalog.IsLanguage)
            .When(request => request.PreferredLanguage is not null)
            .WithMessage("Choose one of the supported languages.")
            .WithErrorCode("TENANT_LANGUAGE_INVALID");
        RuleFor(request => request.PrimaryColor).Must(CreateTenantRequestValidator.IsValidPrimaryColor)
            .WithMessage("PrimaryColor must be a six-digit hexadecimal color such as #35695F.")
            .WithErrorCode("TENANT_COLOR_INVALID");
    }
}

public sealed class CreateTenantDomainRequestValidator : AbstractValidator<CreateTenantDomainRequest>
{
    public CreateTenantDomainRequestValidator()
    {
        RuleFor(request => request.HostName)
            .NotEmpty()
            .MaximumLength(253)
            .Must(IsValidHostName)
            .WithMessage("HostName must be a valid domain or host.")
            .WithErrorCode("TENANT_DOMAIN_HOST_INVALID");
    }

    internal static bool IsValidHostName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            _ = TenantDomainEntity.NormalizeHostName(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }
}

public sealed class UpdateTenantDomainRequestValidator : AbstractValidator<UpdateTenantDomainRequest>
{
    public UpdateTenantDomainRequestValidator()
    {
        RuleFor(request => request.HostName)
            .NotEmpty()
            .MaximumLength(253)
            .Must(CreateTenantDomainRequestValidator.IsValidHostName)
            .WithMessage("HostName must be a valid domain or host.")
            .WithErrorCode("TENANT_DOMAIN_HOST_INVALID");
        RuleFor(request => request)
            .Must(request => !request.IsPrimary || request.IsActive)
            .WithMessage("An inactive host cannot be the primary domain.")
            .WithErrorCode("TENANT_DOMAIN_PRIMARY_INACTIVE");
    }
}

public sealed class AddTenantMemberRequestValidator : AbstractValidator<AddTenantMemberRequest>
{
    public AddTenantMemberRequestValidator()
    {
        RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(254);
    }
}

public sealed class UpdateTenantMemberRequestValidator : AbstractValidator<UpdateTenantMemberRequest>
{
    public UpdateTenantMemberRequestValidator()
    {
        RuleFor(request => request.Status)
            .Must(status => status is TenantUserStatus.Invited or TenantUserStatus.Active or TenantUserStatus.Suspended)
            .WithMessage("Membership status must be Invited, Active, or Suspended.")
            .WithErrorCode("TENANT_MEMBER_STATUS_INVALID");
        RuleFor(request => request)
            .Must(request => !request.IsDefault || request.Status == TenantUserStatus.Active)
            .WithMessage("Only an active membership can be the default tenant.")
            .WithErrorCode("TENANT_MEMBER_DEFAULT_INACTIVE");
    }
}
