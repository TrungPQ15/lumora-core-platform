using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

public interface IEmailVerificationRepository : IRepository<EmailVerificationCodeEntity>
{
    Task<EmailVerificationCodeEntity?> GetLatestActiveAsync(
        Guid userId,
        CancellationToken cancellationToken,
        EmailCodePurpose purpose = EmailCodePurpose.EmailVerification);

    Task<EmailVerificationCodeEntity?> GetLatestPendingAsync(
        Guid userId,
        CancellationToken cancellationToken,
        EmailCodePurpose purpose = EmailCodePurpose.EmailVerification);
}
