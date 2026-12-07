using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Auth.Contracts;

namespace Lumora.Core.Application.Features.Auth.Interfaces;

/// <summary>Finds, links or creates the Lumora account behind a Google, Facebook or Microsoft identity.</summary>
public interface IExternalLoginService
{
    /// <param name="host">The tenant host of the request; a new account joins its public tenant.</param>
    Task<Result<ExternalSignInResolution>> SignInAsync(
        ExternalLoginInfo login,
        string host,
        CancellationToken cancellationToken);

    Task<Result<LinkedLoginsResponse>> LinkAsync(
        Guid userId,
        ExternalLoginInfo login,
        CancellationToken cancellationToken);

    Task<Result<LinkedLoginsResponse>> ListAsync(Guid userId, CancellationToken cancellationToken);

    Task<Result<LinkedLoginsResponse>> UnlinkAsync(
        Guid userId,
        string provider,
        CancellationToken cancellationToken);
}
