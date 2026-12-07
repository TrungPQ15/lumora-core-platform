# Roles per tenant

Source: the owner on 2026-11-26. The Users and Roles pages were shared by the whole platform. The owner sees each
tenant as one office, managed on its own:

- The person who creates a tenant becomes a member of it, with every permission there.
- A public tenant lets people sign up. A private tenant admits people only by invitation.
- The profile menu shows the tenant picker only when the person belongs to two or more tenants.
- Users and Roles show only the current tenant.

Status: **built (2026-11-26)**; tested end to end locally.

## What was there

- `Roles` had no tenant. `UserRoles (UserId, RoleId)` gave a role to the account, so a permission held in one tenant
  held in every tenant.
- Only two roles existed: SuperAdmin, with every permission, and Member. Registering gave the account Member.
- `GET /users` listed every account on the platform, and activating or deactivating acted on the account itself.
- Creating a tenant did not add its creator, so the creator could not switch to it.
- The tenant picker already hid itself for a person with a single tenant (`memberships.length > 1`).

## Decisions (owner, 2026-11-26)

- **TR-D1: platform permissions are separate.** Some permissions are not about any one tenant: tenants, the AI model
  catalog, account deletion, jobs, the plugin catalog, default email templates, legal documents, billing
  administration and Language's learning content. Each of these is marked `Platform`, and only a platform role can hold
  it. Platform roles are given to the account (`UserRoles`) and count in every tenant. Access still depends only on
  permissions: no code checks a role's name.
- **TR-D2: each tenant uses the built-in roles and can add its own.**
  - The built-in roles Owner, Admin and Member exist in every tenant. They are shared templates, and only someone with
    the platform permission "Manage platform roles" can change them.
  - A tenant can also create its own roles. Those roles are visible and assignable only in that tenant.
- **TR-D3: existing assignments moved to every tenant the person belongs to.** Each account's tenant roles were copied
  to all of that account's memberships. SuperAdmin became the platform role and kept only platform permissions; each
  SuperAdmin also became Owner in every one of their tenants.

## Model

| Table | Change |
| --- | --- |
| `Permissions` | `Scope` (`Platform` or `Tenant`), seeded with each code |
| `Roles` | `Scope`, `TenantId` (null for built-in and platform roles); names are unique per tenant (nulls not distinct) |
| `UserRoles` | Platform roles only (account-wide) |
| `TenantUserRoles` (new) | `(TenantUserId, RoleId)`: a member's roles in one tenant; deleted with the membership or the role |

Seeded roles (IDs never change):

| ID | Role | Scope |
| --- | --- | --- |
| 1 | SuperAdmin | Platform: every platform permission |
| 2 | Member | Tenant, built-in: unchanged |
| 3 | Owner | Tenant, built-in: every tenant permission |
| 4 | Admin | Tenant, built-in: every tenant permission except creating, editing, enabling, disabling and deleting roles |

## Rules

- **Permissions in a request:** the account's active platform roles, plus its active roles in the current tenant
  (taken from the `X-Tenant-Id` header or the token) when its membership there is active. The permissions are
  recomputed on every request, so switching tenant changes them straight away.
- **Joining a tenant gives Member.** This applies to public sign-up, accepting an invitation, being added by a
  platform admin, and returning after being removed. Creating a tenant makes the creator an active member with Owner,
  and it becomes the creator's default tenant if they have none.
- **No escalation:**
  - Giving someone a role, or adding permissions to a role, needs every permission involved. Holders of "Manage
    platform roles" are exempt.
  - A platform role can be given or taken away only with "Manage platform roles".
- **Last administrator:**
  - Each tenant keeps at least one active member who can assign roles and see users (`CAN_VIEW_ROLE`,
    `CAN_ASSIGN_ROLE`, `CAN_VIEW_USER`).
  - The platform keeps at least one active account with "Manage platform roles".
- **Users page:** shows the members of the current tenant.
  - Deactivate and Reactivate suspend and resume the person's membership in this tenant only.
  - "Remove from tenant" ends the membership and drops its roles.
  - Deleting an account (moving it to the trash) is still a platform action.
- **Roles page:** shows the built-in roles, this tenant's roles and, for holders of "Manage platform roles", the
  platform roles.
  - The permission list only offers permissions of the role's scope.
  - Built-in roles are read-only unless you hold "Manage platform roles".
- Switching tenant and listing your own tenants need only a signed-in account, not a permission, because those
  permissions now depend on the tenant.

## Tasks

- [x] Core model: `PermissionScope`, `Roles.Scope`/`TenantId`, `TenantUserRoles`, seeds (Owner, Admin, the new
  permission 94 "Manage platform roles"), `ProductPermissionSeed` scope, migration SQL helper for products.
- [x] Core access: permissions per tenant in the token check, `/auth/me`, sign-in and tenant switch; support directory
  and delegated agent principals use tenant roles.
- [x] Core services: roles and role assignments per tenant, escalation and last-administrator guards, Users list of the
  tenant's members, suspend/reactivate/remove membership, Member on joining, Owner for the tenant creator.
- [x] Language: permission scopes in its seed, migration with the data move (backup first).
- [x] Web: Roles page (scope, built-in, permission filter), Users page (members, roles in this tenant, remove from
  tenant), refresh the tenant picker after creating a tenant; 5 locales.
- [x] Tests, then one end-to-end pass.

## What was built

- Core model:
  - `PermissionScope` on `Permissions` and `Roles`.
  - `Roles.TenantId`, with a unique (tenant, name) index where nulls are not distinct.
  - `TenantUserRoles`.
  - Permission 94 `CAN_MANAGE_PLATFORM_ROLES`.
  - Seeds: Owner (3) and Admin (4).
  - Default grants are computed from the scope:
    - SuperAdmin gets the platform permissions.
    - Owner gets the tenant permissions.
    - Admin gets the tenant permissions except role editing.
  - `ProductPermissionSeed` takes a scope. A product's permission goes to those default roles, plus any extra roles of
    the same scope.
- Data move: `migrationBuilder.MoveRolesToTenants()` (`CoreMigrationSql`). Each product calls it at the end of its
  migration. In Language this is migration `TenantRoles`, backed up first to
  `dev-tools/db-backups/before-tenant-roles-20261126.dump`.
- Access:
  - The token check computes permissions from the `X-Tenant-Id` header, or from the token's tenant.
  - `/auth/me`, sign-in and tenant switch use the same rule.
  - `/auth/tenant-memberships` and `/auth/tenant-context` need only a signed-in account.
  - The support directory and delegated agent principals read tenant roles.
- Services:
  - `RoleService` and `UserRoleManagementService` handle visibility, editability, permission scope, escalation and
    last administrator.
  - `UserManagementService` suspends, resumes and removes a membership in the tenant.
  - `GET /users` lists the tenant's people.
  - New endpoint `DELETE /users/{id}/membership` (needs `CAN_MANAGE_USER`).
  - Joining a tenant gives Member, and so does returning after removal. The tenant creator gets Owner.
- Language: Learning.View is a tenant permission; managing learning content, settings and progress is platform-wide.
- Web:
  - Roles page:
    - Badges for Platform and Built-in roles.
    - The permission list is filtered by the role's scope.
    - Built-in roles are read-only ("Shared by every workspace").
    - A "Platform role" option when creating a role.
  - Users page:
    - Status per tenant: invited, deactivated here, active.
    - The roles dialog separates the roles of this workspace from platform roles.
    - New action "Remove from workspace"; "Delete account" stays as the platform action.
  - The tenant picker refreshes after a tenant is created, and anyone signed in can use it. 5 locales.

## Results (2026-11-26)

Test runs: Core 903, Language 865, core web 252, language web 314.

`dev-tools/e2e/tenant-roles-live.mjs` passed 30/30:

- A platform admin is a plain Member inside Lumora: they have platform permissions only, and no Users or Roles pages
  there.
- Creating a tenant makes the creator an active Owner there, and the tenant picker appears.
- Users lists only the tenant's people.
- A rider added to the tenant joins as Member. After being given Admin they administer that tenant, but in Lumora they
  are still only a Member.
- An Admin cannot make themselves Owner, take a platform role, or create roles.
- The tenant's own role is visible only in that tenant.
- "Remove from workspace" ends the membership and drops its roles, keeps the account, and blocks further access.
- Nobody can remove themselves.

`deletion-retention-live.mjs` still passes 41/41. The E2E scripts that grant SuperAdmin now also give Owner in the
tenant.

## Notes

- Products other than Language must add a migration after updating the Core packages, and call `MoveRolesToTenants()`
  at its end.
- The tenant picker is at the top of the sidebar, as before. It is not in the profile menu.

## Authority guard (2026-12-06)

A person's power is the set of permissions they hold. `IAuthorityGuard` (Application, AccessControl) lets a caller change
a role, or a person's roles, status or membership, only when every permission of that role or person is among the
caller's; equals may manage each other, everyone may manage themselves (within the existing self rules).

- `RoleService`: a role holding a permission the caller lacks is read-only to them (`ROLE_HIGHER_AUTHORITY`, and
  `IsEditable` false in lists). Nobody grants a permission they do not hold; "Manage platform roles" is no longer an
  exception to that.
- `UserRoleManagementService`: giving or taking any role (platform roles included) needs every permission of the role
  and must not touch a person above the caller.
- `UserManagementService` (suspend, restore, remove from the workspace, delete) and `TenantMembershipManagementService`
  (update, remove) refuse a person above the caller.
- Before this, a member given "Manage roles" could take roles from an Owner, and "Manage platform roles" could take
  SuperAdmin from a SuperAdmin. Tests: `TenantRolesTests` (three authority cases); live check
  `dev-tools/e2e/lumora-ads/role-authority.mjs`.
- Departments (same day): a department opens what is shared with it (agents, ontology packs, support routing, campaign
  audiences), so `DepartmentService` refuses adding yourself unless you hold the Owner role's permissions
  (`DEPARTMENT_SELF_JOIN`; leaving is always allowed) and refuses adding, moving or removing someone above you
  (`ROLE_HIGHER_AUTHORITY`). Removing someone from the workspace (Users or Tenant management) also removes their
  department memberships, so an invitation back does not restore what their old department opened. The delete dialog
  says that shares and support rules of the department go with it. Live check `dev-tools/e2e/lumora-ads/department-authority.mjs`.
