using Microsoft.EntityFrameworkCore.Migrations;

namespace Lumora.Core.Infrastructure.Persistence;

/// <summary>Data moves that a product's migration runs once, after the schema change that needs them.</summary>
public static class CoreMigrationSql
{
    /// <summary>
    /// Roles per tenant (2026-11-26). Run at the end of the migration that adds <c>TenantUserRoles</c>,
    /// <c>Roles.Scope</c>/<c>TenantId</c>, <c>Permissions.Scope</c> and the Owner and Admin roles:
    /// <list type="number">
    /// <item>tenant roles an account held move to every tenant it belongs to, and leave <c>UserRoles</c>;</item>
    /// <item>holders of a platform role (SuperAdmin) become Owner of each of their tenants;</item>
    /// <item>a member left without a role in a tenant gets Member there.</item>
    /// </list>
    /// </summary>
    public static MigrationBuilder MoveRolesToTenants(this MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "Roles" SET "Scope" = 'Tenant' WHERE "Scope" = '';
            UPDATE "Permissions" SET "Scope" = 'Tenant' WHERE "Scope" = '';

            INSERT INTO "TenantUserRoles" ("TenantUserId", "RoleId", "CreatedAt")
            SELECT membership."Id", assignment."RoleId", now()
            FROM "UserRoles" assignment
            JOIN "Roles" role ON role."Id" = assignment."RoleId" AND role."Scope" = 'Tenant'
            JOIN "TenantUsers" membership ON membership."UserId" = assignment."UserId" AND membership."Status" <> 'REMOVED'
            ON CONFLICT DO NOTHING;

            DELETE FROM "UserRoles" assignment
            USING "Roles" role
            WHERE role."Id" = assignment."RoleId" AND role."Scope" = 'Tenant';

            INSERT INTO "TenantUserRoles" ("TenantUserId", "RoleId", "CreatedAt")
            SELECT membership."Id", 3, now()
            FROM "UserRoles" assignment
            JOIN "Roles" role ON role."Id" = assignment."RoleId" AND role."Scope" = 'Platform'
            JOIN "TenantUsers" membership ON membership."UserId" = assignment."UserId" AND membership."Status" <> 'REMOVED'
            ON CONFLICT DO NOTHING;

            INSERT INTO "TenantUserRoles" ("TenantUserId", "RoleId", "CreatedAt")
            SELECT membership."Id", 2, now()
            FROM "TenantUsers" membership
            WHERE membership."Status" <> 'REMOVED'
              AND NOT EXISTS (SELECT 1 FROM "TenantUserRoles" held WHERE held."TenantUserId" = membership."Id")
            ON CONFLICT DO NOTHING;
            """);
        return migrationBuilder;
    }
}
