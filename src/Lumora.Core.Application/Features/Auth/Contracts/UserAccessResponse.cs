namespace Lumora.Core.Application.DTOs;

public sealed record UserAccessResponse(
    string[] Roles,
    string[] Permissions);