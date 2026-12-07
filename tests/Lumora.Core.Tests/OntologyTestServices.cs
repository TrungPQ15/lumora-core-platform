using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lumora.Core.Tests;

// Real ontology services over a test database, for a caller with the given permissions.
internal static class OntologyTestServices
{
    // For pack tests that upload no source files: publishing re-indexes nothing.
    public sealed class NoSourceIndexer : Lumora.Core.Application.Features.Ontology.Engine.IOntologySourceIndexer
    {
        public int Calls { get; private set; }

        public Task ReindexPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    public static ICurrentUser CurrentUser(Guid userId, params string[] permissions)
    {
        var proxy = DispatchProxy.Create<ICurrentUser, CurrentUserProxy>();
        ((CurrentUserProxy)(object)proxy).Set(userId, permissions);
        return proxy;
    }

    // The object read path as the runtime uses it (roles come from the user id each call passes).
    public static OntologyObjectService Objects(CoreTestDbContext db, params IOntologySystemSource[] systemSources)
    {
        var access = Access(db, Guid.Empty);
        return new(new OntologyPackRepository(db), new OntologyObjectRepository(db), access, systemSources, Callers(db, access));
    }

    // Role on the ontology and account email for object security policies, read from the test database.
    public static OntologyCallerResolver Callers(CoreTestDbContext db, IOntologyAccessService access) =>
        new(access, new OntologyPackRepository(db), new UserRepository(db, []));

    public static OntologyAccessService Access(CoreTestDbContext db, Guid userId, params string[] permissions) =>
        new(new OntologyPackRepository(db), CurrentUser(userId, permissions));

    // Phase 15: what a workspace role used to give, as a share on one ontology (Viewer: view; Editor: view and manage;
    // Owner: everything).
    public static async Task ShareAsync(CoreTestDbContext db, Guid tenantId, Guid packId, params (Guid User, OntologyRole Role)[] people)
    {
        foreach (var (user, role) in people)
            db.Add(new OntologyPackShareEntity
            {
                TenantId = tenantId,
                PackId = packId,
                UserId = user,
                Permissions = OntologyAccessPolicy.FromRole(role),
                SharedByUserId = Guid.Empty
            });
        await db.SaveChangesAsync();
    }

    public static AgentOntologyScopeService Scope(CoreTestDbContext db, Guid userId, params string[] permissions) =>
        new(new OntologyPackRepository(db), Access(db, userId, permissions));

    // The agent works with these ontologies, following each one's latest published version.
    public static AgentEntity Use(AgentEntity agent, params Guid[] packIds)
    {
        foreach (var packId in packIds)
            agent.Ontologies.Add(new AgentOntologyPackEntity
            { TenantId = agent.TenantId, AgentId = agent.Id, PackId = packId, Position = agent.Ontologies.Count });
        return agent;
    }

    public static Lumora.Core.Application.Features.Agents.Contracts.AgentOntologyScopeRequest Choose(params Guid[] packIds) =>
        new(packIds.Select(id => new Lumora.Core.Application.Features.Agents.Contracts.AgentOntologyRequest(id)).ToArray());

    public static AgentOntologyContextProvider Context(CoreTestDbContext db) =>
        new(new OntologyPackRepository(db), new OntologyModelCache(), NullLogger<AgentOntologyContextProvider>.Instance);

    // The action service as the runtime and history use it (roles come from the user id each call passes).
    public static OntologyActionService Actions(CoreTestDbContext db, params string[] permissions)
    {
        var access = Access(db, Guid.Empty, permissions);
        return new(new OntologyPackRepository(db), new OntologyActionRepository(db),
            new OntologyObjectService(new OntologyPackRepository(db), new OntologyObjectRepository(db), access, [], Callers(db, access)),
            access, [], new UnitOfWork(db), new NoAudit(), Notifier(db), NullLogger<OntologyActionService>.Instance);
    }

    // The real notifier over the test database (notifications are rows the tests can read).
    public static OntologyActionNotifier Notifier(CoreTestDbContext db) => new(
        new OntologyPackRepository(db),
        new Lumora.Core.Infrastructure.Repositories.NotificationRepository(db),
        new Lumora.Core.Infrastructure.Repositories.NotificationPreferenceRepository(db),
        new UnitOfWork(db), NullLogger<OntologyActionNotifier>.Instance);

    private sealed class NoAudit : Lumora.Core.Application.Features.Audit.Interfaces.IAuditLogWriter
    {
        public Task WriteAsync(Lumora.Core.Application.Features.Audit.Contracts.AuditLogEntry entry, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    public class CurrentUserProxy : DispatchProxy
    {
        private Guid _userId;
        private IReadOnlyCollection<string> _permissions = [];

        public void Set(Guid userId, IReadOnlyCollection<string> permissions)
        {
            _userId = userId;
            _permissions = permissions;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_UserId" => _userId,
            "get_Permissions" => _permissions,
            "get_IsAuthenticated" => true,
            _ => throw new NotSupportedException(method?.Name)
        };
    }
}
