namespace Lumora.Core.Domain.Entities;

/// <summary>A department of a tenant; departments nest under a parent of the same tenant.</summary>
public sealed class DepartmentEntity
{
    public const int MaxNameLength = 120;
    public const int MaxDescriptionLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A user's membership of a department; a user can belong to several departments.</summary>
public sealed class DepartmentMemberEntity
{
    public Guid DepartmentId { get; set; }
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    public Guid? AddedByUserId { get; set; }

    public UserEntity User { get; set; } = null!;
}
