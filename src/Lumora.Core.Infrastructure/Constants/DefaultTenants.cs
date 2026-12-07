namespace Lumora.Core.Infrastructure.Constants;

public static class DefaultTenants
{
    public static readonly Guid ManageId = new("019a0d00-0000-7000-8000-000000000001");
    public static readonly Guid ManageDomainId = new("019a0d00-0000-7000-8000-000000000002");
    public static readonly DateTime SeedTimestamp = new(2026, 10, 22, 0, 0, 0, DateTimeKind.Utc);
}
