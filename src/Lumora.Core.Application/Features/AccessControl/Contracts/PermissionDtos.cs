using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lumora.Core.Application.DTOs;

/// <summary>A permission; <c>Scope</c> is <c>Platform</c> or <c>Tenant</c>.</summary>
public record PermissionResponse(int Id, string Code, string Type, JsonDocument? Metadata, string Scope = "Tenant");

public record PermissionGroupResponse(
  string Type,
  IReadOnlyList<PermissionResponse> Permissions);