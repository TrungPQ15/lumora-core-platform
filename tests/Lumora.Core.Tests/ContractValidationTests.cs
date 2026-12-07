using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.AccessControl.Validators;
using Lumora.Core.Application.Features.Auth.Validators;
using Lumora.Core.Application.Validators;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class ContractValidationTests
{
    [Fact]
    public void Signup_requires_a_valid_email_and_password()
    {
        var validator = new UserRequestValidator();

        var invalid = validator.Validate(new UserRequest(
            "not-an-email",
            null,
            null,
            "short"));

        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Errors, error => error.PropertyName == nameof(UserRequest.Email));
        Assert.Contains(invalid.Errors, error => error.PropertyName == nameof(UserRequest.Password));
    }

    [Fact]
    public void Signup_accepts_the_backend_password_policy()
    {
        var validator = new UserRequestValidator();

        var result = validator.Validate(new UserRequest(
            "user@example.com",
            "First",
            "Last",
            "password-123"));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Role_requests_reject_invalid_permission_ids()
    {
        var validator = new CreateRoleRequestValidator();

        var result = validator.Validate(new CreateRoleRequest(
            "Reader",
            "Read access",
            [0]));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName.Contains(nameof(CreateRoleRequest.PermissionIds)));
    }

    [Fact]
    public void Pagination_query_rejects_page_size_above_the_contract_limit()
    {
        var validator = new PageQueryValidator();

        var result = validator.Validate(new PageQuery { Page = 1, PageSize = 101 });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(PageQuery.PageSize));
    }

    [Fact]
    public void Verification_code_requires_exactly_six_digits()
    {
        var validator = new ConfirmEmailRequestValidator();

        var result = validator.Validate(new ConfirmEmailRequest(
            "user@example.com",
            "12345"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(ConfirmEmailRequest.Code));
    }

    [Fact]
    public void Verification_code_rejects_missing_code()
    {
        var validator = new ConfirmEmailRequestValidator();

        var result = validator.Validate(new ConfirmEmailRequest(
            "user@example.com",
            string.Empty));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(ConfirmEmailRequest.Code));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("12a456")]
    public void Two_factor_code_requires_six_digits(string code)
    {
        var validator = new TwoFactorCodeRequestValidator();

        var result = validator.Validate(new TwoFactorCodeRequest(code));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(TwoFactorCodeRequest.Token));
    }

    [Fact]
    public void Two_factor_signin_requires_a_challenge_and_six_digit_code()
    {
        var validator = new TwoFactorSignInRequestValidator();

        var result = validator.Validate(new TwoFactorSignInRequest("", "12345"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(TwoFactorSignInRequest.TwoFactorToken));
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(TwoFactorSignInRequest.Token));
    }

    [Fact]
    public void Password_change_requires_a_current_and_eight_character_new_password()
    {
        var validator = new ChangePasswordRequestValidator();

        var result = validator.Validate(new ChangePasswordRequest("", "short"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(ChangePasswordRequest.CurrentPassword));
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(ChangePasswordRequest.NewPassword));
    }
}
