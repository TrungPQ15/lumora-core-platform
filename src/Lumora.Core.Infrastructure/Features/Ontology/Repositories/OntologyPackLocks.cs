using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

// One transaction-scoped PostgreSQL advisory lock per pack serializes the writers of a pack's objects: actions (and
// reverts) and re-indexing, which reads the actions' edit patches and replaces rows. Released at commit or rollback.
internal static class OntologyPackLocks
{
    public static async Task AcquireAsync(DbContext context, Guid tenantId, Guid packId, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational()) return;
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The pack write lock must be taken inside a transaction.");
        var key = Key(tenantId, packId);
        await context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", cancellationToken);
    }

    // Stable 64-bit key from both identifiers (advisory locks are database-wide).
    internal static long Key(Guid tenantId, Guid packId)
    {
        Span<byte> tenant = stackalloc byte[16];
        Span<byte> pack = stackalloc byte[16];
        tenantId.TryWriteBytes(tenant);
        packId.TryWriteBytes(pack);
        var key = 0x4C4F4E544F4C4F47L; // "LONTOLOG": keeps these keys apart from other features' advisory locks.
        for (var index = 0; index < 16; index += 8)
            key = key * 31 ^ BitConverter.ToInt64(pack[index..]) ^ BitConverter.ToInt64(tenant[index..]) * 17;
        return key;
    }
}
