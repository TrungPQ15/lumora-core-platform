using Microsoft.AspNetCore.Identity;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Services;

public class PasswordService : IPasswordService
{
    private readonly PasswordHasher<UserEntity> _passwordHasher = new();

    public string HashPassword(UserEntity user, string password)
    {
        return _passwordHasher.HashPassword(user, password);
    }

    public bool VerifyPassword(UserEntity user, string hashedPassword, string providedPassword)
    {
        var result = _passwordHasher.VerifyHashedPassword(user, hashedPassword, providedPassword);
        return result == PasswordVerificationResult.Success ||
          result == PasswordVerificationResult.SuccessRehashNeeded;
    }
}