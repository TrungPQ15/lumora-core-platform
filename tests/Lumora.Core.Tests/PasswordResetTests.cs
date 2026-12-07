using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class PasswordResetTests
{
    [Fact]
    public async Task A_code_by_email_sets_a_new_password_confirms_the_email_and_signs_out_everywhere()
    {
        using var setup = new Setup();
        var requested = await setup.Service.RequestAsync("  rider@example.test ", default);
        Assert.True(requested.IsSuccess);
        var sent = Assert.Single(setup.Published);
        Assert.Equal(("rider@example.test", EmailTemplateCatalog.PasswordReset), (sent.Email, sent.Template));
        Assert.Matches("^[0-9]{6}$", sent.Code);
        Assert.Equal(EmailCodePurpose.PasswordReset, setup.Db.EmailVerificationCode.Single().Purpose);

        // A wrong code counts as a failed attempt and changes nothing.
        Assert.Equal(AuthErrors.VerificationCodeInvalid,
            (await setup.Service.ResetAsync(new("rider@example.test", sent.Code == "000000" ? "111111" : "000000", "new-pass-123"), default)).Error);
        Assert.Equal(1, setup.Db.EmailVerificationCode.Single().FailedAttempts);
        Assert.True(new PasswordService().VerifyPassword(setup.User, setup.User.PasswordHash!, "old-pass-123"));

        Assert.True((await setup.Service.ResetAsync(new("rider@example.test", sent.Code, "new-pass-123"), default)).IsSuccess);
        Assert.True(new PasswordService().VerifyPassword(setup.User, setup.User.PasswordHash!, "new-pass-123"));
        Assert.True(setup.User.IsVerified);
        Assert.Equal(setup.User.Id, Assert.Single(setup.Revoked));
        // A code works once.
        Assert.Equal(AuthErrors.VerificationCodeInvalid, (await setup.Service.ResetAsync(new("rider@example.test", sent.Code, "again-123"), default)).Error);
    }

    [Fact]
    public async Task Unknown_emails_get_the_same_answer_and_no_email_and_codes_keep_to_their_purpose()
    {
        using var setup = new Setup();
        Assert.True((await setup.Service.RequestAsync("nobody@example.test", default)).IsSuccess);
        Assert.Empty(setup.Published);

        // An email-verification code cannot reset a password.
        setup.Db.EmailVerificationCode.Add(new EmailVerificationCodeEntity
        {
            UserId = setup.User.Id,
            Purpose = EmailCodePurpose.EmailVerification,
            ExpiresAt = DateTime.UtcNow.AddMinutes(10),
            CodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("246810")))
        });
        await setup.Db.SaveChangesAsync();
        Assert.Equal(AuthErrors.VerificationCodeInvalid, (await setup.Service.ResetAsync(new("rider@example.test", "246810", "new-pass-123"), default)).Error);

        // A second request inside the cooldown is refused.
        Assert.True((await setup.Service.RequestAsync("rider@example.test", default)).IsSuccess);
        Assert.Equal(AuthErrors.VerificationCodeCooldown, (await setup.Service.RequestAsync("rider@example.test", default)).Error);
        // Too short a password is refused before any code is checked.
        Assert.Equal(UserErrors.PasswordRequired, (await setup.Service.ResetAsync(new("rider@example.test", setup.Published[0].Code, "short"), default)).Error);
    }

    private sealed class Setup : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public UserEntity User { get; }
        public List<(string Email, string Code, string Template)> Published { get; } = [];
        public List<Guid> Revoked { get; } = [];
        public PasswordResetService Service { get; }

        public Setup()
        {
            User = new UserEntity { Email = "rider@example.test", FirstName = "Bike", LastName = "Rider", IsActive = true, IsVerified = false };
            User.PasswordHash = new PasswordService().HashPassword(User, "old-pass-123");
            Db.Add(User);
            Db.SaveChanges();
            var publisher = DispatchProxy.Create<IEmailVerificationMessagePublisher, Recorder>();
            ((Recorder)(object)publisher).OnCall = args => Published.Add(((string)args[0]!, (string)args[1]!, (string)args[4]!));
            var sessions = DispatchProxy.Create<IDeviceSessionRepository, Recorder>();
            ((Recorder)(object)sessions).OnCall = args => Revoked.Add((Guid)args[0]!);
            Service = new PasswordResetService(new UserRepository(Db, []), new EmailVerificationRepository(Db), publisher,
                new PasswordService(), sessions, new UnitOfWork(Db), Options.Create(new EmailVerificationOptions()));
        }

        public void Dispose() => Db.Dispose();
    }

    public class Recorder : DispatchProxy
    {
        public Action<object?[]> OnCall { get; set; } = _ => { };

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            OnCall(args ?? []);
            return method!.ReturnType == typeof(Task<int>) ? Task.FromResult(1) : Task.CompletedTask;
        }
    }
}
