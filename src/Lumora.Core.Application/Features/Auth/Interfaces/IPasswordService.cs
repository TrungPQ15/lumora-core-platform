using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Services;

public interface IPasswordService
{
    string HashPassword(UserEntity user, string password);
    bool VerifyPassword(UserEntity user, string hashedPassword, string providedPassword);
}
