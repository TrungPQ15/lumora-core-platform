using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

public sealed class UserQueryService : IUserQueryService
{
    private readonly IUserRepository _userRepository;
    private readonly ITenantUserRepository _tenantUserRepository;

    public UserQueryService(IUserRepository userRepository, ITenantUserRepository tenantUserRepository)
    {
        _userRepository = userRepository;
        _tenantUserRepository = tenantUserRepository;
    }

    public async Task<Result<UserResponse>> GetByIdAsync(
      Guid userId,
      CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

        return user is null
          ? Result<UserResponse>.Failure(UserErrors.NotFound)
          : Result<UserResponse>.Success(new UserResponse(
            user.Email,
            user.FirstName,
            user.LastName,
            user.Id,
            BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName)));
    }

    public async Task<Result<UserResponse>> GetMemberByIdAsync(
      Guid tenantId,
      Guid userId,
      CancellationToken cancellationToken)
    {
        var membership = await _tenantUserRepository.GetByTenantAndUserAsync(tenantId, userId, cancellationToken);
        return membership is null || membership.Status == TenantUserStatus.Removed
          ? Result<UserResponse>.Failure(UserErrors.NotFound)
          : await GetByIdAsync(userId, cancellationToken);
    }

    public async Task<Result<PagedResult<ManagedUserResponse>>> ListPaginationAsync(
      Guid tenantId,
      PageQuery pageQuery,
      CancellationToken cancellationToken)
    {
        var page = Math.Max(pageQuery.Page ?? 1, 1);
        var pageSize = Math.Clamp(pageQuery.PageSize ?? 10, 1, 100);
        var members = await _tenantUserRepository.ListMembersAsync(
          tenantId, page, pageSize, pageQuery.SearchTerm, cancellationToken);
        var totalItems = await _tenantUserRepository.CountMembersAsync(tenantId, pageQuery.SearchTerm, cancellationToken);

        return Result<PagedResult<ManagedUserResponse>>.Success(
          new PagedResult<ManagedUserResponse>(
            members.Select(member => new ManagedUserResponse(
              member.User.Email,
              member.User.FirstName,
              member.User.LastName,
              member.UserId,
              member.User.IsActive && member.Status == TenantUserStatus.Active,
              member.User.IsVerified,
              BrandingImages.UserAvatarUrl(member.UserId, member.User.AvatarBlobName),
              member.Status.ToString())).ToList(),
            page,
            (int)Math.Ceiling((double)totalItems / pageSize),
            pageSize,
            totalItems));
    }
}
