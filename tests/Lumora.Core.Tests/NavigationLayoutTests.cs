using Lumora.Core.Application.Features.Navigation;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class NavigationLayoutTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public async Task A_tenant_without_a_layout_uses_the_default_and_can_save_and_reset_its_own()
    {
        await using var db = InMemoryAppDb.Create();
        var service = new NavigationLayoutService(new TenantNavigationLayoutRepository(db), new UserRepository(db, []));
        db.Add(new Lumora.Core.Domain.Entities.UserEntity { Id = Admin, Email = "admin@example.test", FirstName = "Bike", LastName = "Admin" });
        await db.SaveChangesAsync();
        Assert.Null((await service.GetAsync(Tenant, CancellationToken.None)).Groups);

        var saved = await service.UpdateAsync(Tenant, Admin, new([
            new("people", null, "nav.group.people", ["/users", " /departments "]),
            new("daily", "  Hay dùng ", null, ["/agents"])
        ]), CancellationToken.None);
        Assert.True(saved.IsSuccess);
        var read = await service.GetAsync(Tenant, CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(read.UpdatedByName));
        var groups = read.Groups!;
        Assert.Equal(["people", "daily"], groups.Select(group => group.Id));
        Assert.Equal("Hay dùng", groups[1].Label);
        Assert.Equal(["/users", "/departments"], groups[0].Hrefs);

        Assert.True((await service.UpdateAsync(Tenant, Admin, new([]), CancellationToken.None)).IsSuccess);
        Assert.Empty((await service.GetAsync(Tenant, CancellationToken.None)).Groups!);

        Assert.True((await service.UpdateAsync(Tenant, Admin, new(null), CancellationToken.None)).IsSuccess);
        Assert.Null((await service.GetAsync(Tenant, CancellationToken.None)).Groups);
    }

    [Theory]
    [InlineData("Bad Id", "Name", null, "/users")]
    [InlineData("people", null, null, "/users")]
    [InlineData("people", null, "settings.title", "/users")]
    [InlineData("people", "Name", null, "https://example.test")]
    [InlineData("people", "Name", null, "//example.test")]
    [InlineData("people", "A name that is far too long for a menu group heading", null, "/users")]
    public void Invalid_groups_are_refused(string id, string? label, string? labelKey, string href) =>
        Assert.NotNull(NavigationLayoutService.Normalize([new(id, label, labelKey, [href])]).Error);

    [Fact]
    public void A_page_belongs_to_one_group_and_ids_are_unique()
    {
        Assert.NotNull(NavigationLayoutService.Normalize([new("a", "A", null, ["/users"]), new("b", "B", null, ["/users"])]).Error);
        Assert.NotNull(NavigationLayoutService.Normalize([new("a", "A", null, ["/users"]), new("a", "B", null, ["/agents"])]).Error);
        Assert.NotNull(NavigationLayoutService.Normalize([new("a", "A", null, [])]).Error);
    }
}
