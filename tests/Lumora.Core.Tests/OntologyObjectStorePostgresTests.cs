using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class OntologyPostgresFactAttribute : FactAttribute
{
    public OntologyPostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LUMORA_ONTOLOGY_TEST_CONNECTION")))
            Skip = "Requires LUMORA_ONTOLOGY_TEST_CONNECTION to a migrated lumora_ontology_verify_* database.";
    }
}

/// <summary>
/// The PostgreSQL pushdown must return what the reference evaluator returns. Each case runs on both, inside a
/// transaction that is rolled back, against an isolated verification database.
/// </summary>
public sealed class OntologyObjectStorePostgresTests
{
    private static CoreTestDbContext Context()
    {
        var connection = Environment.GetEnvironmentVariable("LUMORA_ONTOLOGY_TEST_CONNECTION")!;
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        if (parsed.Host is not ("localhost" or "127.0.0.1" or "::1") ||
            parsed.Database?.StartsWith("lumora_ontology_verify_", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Ontology PostgreSQL tests run only against a loopback lumora_ontology_verify_* database.");
        return new(new DbContextOptionsBuilder<CoreTestDbContext>().UseNpgsql(connection).Options);
    }

    [OntologyPostgresFact]
    public async Task Actions_and_re_indexing_of_a_pack_wait_for_each_other()
    {
        var (tenantId, packId) = (Guid.NewGuid(), Guid.NewGuid());
        await using var action = Context();
        await using var transaction = await action.Database.BeginTransactionAsync();
        await new OntologyActionRepository(action).LockPackAsync(tenantId, packId, default);

        await using var indexer = Context();
        var reindex = new OntologyObjectRepository(indexer).RunWithPackLockAsync(tenantId, packId, _ => Task.CompletedTask, default);
        await Task.Delay(500);
        Assert.False(reindex.IsCompleted);
        // Another pack is not blocked.
        await using var other = Context();
        await new OntologyObjectRepository(other).RunWithPackLockAsync(tenantId, Guid.NewGuid(), _ => Task.CompletedTask, default)
            .WaitAsync(TimeSpan.FromSeconds(5));

        await transaction.CommitAsync();
        await reindex.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [OntologyPostgresFact]
    public async Task Every_system_source_translates_its_pushed_filters_to_sql()
    {
        await using var context = Context();
        var user = OntologyTestServices.CurrentUser(Guid.NewGuid());
        IOntologySystemSource[] sources =
        [
            new Lumora.Core.Infrastructure.Features.Ontology.Services.AgentsSystemSource(context, user),
            new Lumora.Core.Infrastructure.Features.Ontology.Services.ThreadsSystemSource(context),
            new Lumora.Core.Infrastructure.Features.Ontology.Services.MessagesSystemSource(context),
            new Lumora.Core.Infrastructure.Features.Ontology.Services.FilesSystemSource(context),
            new Lumora.Core.Infrastructure.Features.Ontology.Services.KnowledgeFilesSystemSource(context, user),
            new Lumora.Core.Infrastructure.Features.Ontology.Services.RunsSystemSource(context)
        ];
        string[] ids = [Guid.NewGuid().ToString(), "not-a-guid"];
        foreach (var source in sources)
        {
            var fields = Lumora.Core.Application.Features.Ontology.Language.OntologySystemSources.Fields[source.Key];
            var filters = fields.SelectMany<string, OntologySystemFilter>(field => field switch
            {
                "id" or "agentId" or "threadId" => [new(field, OntologyFilterOperator.In, ids)],
                _ when field.EndsWith("At", StringComparison.Ordinal) =>
                    [new(field, OntologyFilterOperator.GreaterOrEqual, ["2026-01-01"]), new(field, OntologyFilterOperator.LessThan, ["2030-01-01T00:00:00Z"])],
                _ => [new(field, OntologyFilterOperator.Equals, ["Active"])]
            }).ToArray();

            var rows = await source.ReadAsync(Guid.NewGuid(), Guid.NewGuid(), filters, 10, default);

            Assert.Empty(rows);
        }
    }

    [OntologyPostgresFact]
    public async Task Writes_that_race_on_a_unique_rule_are_refused_by_the_database_not_thrown()
    {
        var tenantId = Guid.Parse("019a0d00-0000-7000-8000-000000000001");
        var apiName = $"Race_{Guid.NewGuid():N}";
        try
        {
            // Pack API names: both requests passed their own check; the index refuses the second.
            OntologyPackEntity Pack() => new() { TenantId = tenantId, ApiName = apiName, DisplayName = "Race" };
            await using var first = Context();
            await using var second = Context();
            var pack = Pack();
            first.Add(pack);
            second.Add(Pack());
            Assert.True(await new OntologyPackRepository(first).SaveChangesAsync(default));
            Assert.False(await new OntologyPackRepository(second).SaveChangesAsync(default));

            // One draft per pack.
            await using var draftA = Context();
            await using var draftB = Context();
            draftA.Add(new OntologyPackVersionEntity { TenantId = tenantId, PackId = pack.Id, Number = 1 });
            draftB.Add(new OntologyPackVersionEntity { TenantId = tenantId, PackId = pack.Id, Number = 2 });
            Assert.True(await new OntologyPackRepository(draftA).SaveChangesAsync(default));
            Assert.False(await new OntologyPackRepository(draftB).SaveChangesAsync(default));

        }
        finally
        {
            await using var cleanup = Context();
            await cleanup.Database.ExecuteSqlAsync($"""
                DELETE FROM "OntologyPackVersions" WHERE "PackId" IN (SELECT "Id" FROM "OntologyPacks" WHERE "ApiName" = {apiName});
                DELETE FROM "OntologyPacks" WHERE "ApiName" = {apiName};
                """);
        }
    }

    public static IEnumerable<object[]> Cases()
    {
        static OntologyObjectFilter F(string property, OntologyFilterOperator op, OntologyValueKind kind, params string[] values) =>
            new(property, op, kind, values);
        yield return ["eq text", new OntologyObjectFilter[] { F("officeCode", OntologyFilterOperator.Equals, OntologyValueKind.Text, "TK1") }, null!];
        yield return ["ne text", new[] { F("status", OntologyFilterOperator.NotEquals, OntologyValueKind.Text, "Won") }, null!];
        yield return ["gt number", new[] { F("contractValue", OntologyFilterOperator.GreaterThan, OntologyValueKind.Number, "300") }, null!];
        yield return ["lte number", new[] { F("contractValue", OntologyFilterOperator.LessOrEqual, OntologyValueKind.Number, "210") }, null!];
        yield return ["date range", new[] { F("submittedOn", OntologyFilterOperator.GreaterOrEqual, OntologyValueKind.Date, "2026-04-01"),
            F("submittedOn", OntologyFilterOperator.LessThan, OntologyValueKind.Date, "2026-07-01") }, null!];
        yield return ["contains", new[] { F("name", OntologyFilterOperator.Contains, OntologyValueKind.Text, "RE") }, null!];
        yield return ["contains wildcard is literal", new[] { F("name", OntologyFilterOperator.Contains, OntologyValueKind.Text, "%") }, null!];
        yield return ["in text", new[] { F("status", OntologyFilterOperator.In, OntologyValueKind.Text, "Draft", "Lost") }, null!];
        yield return ["in number", new[] { F("contractValue", OntologyFilterOperator.In, OntologyValueKind.Number, "95", "880.0") }, null!];
        yield return ["is null", new[] { F("submittedOn", OntologyFilterOperator.IsNull, OntologyValueKind.Date) }, null!];
        yield return ["is not null", new[] { F("submittedOn", OntologyFilterOperator.IsNotNull, OntologyValueKind.Date) }, null!];
        yield return ["sort number desc", Array.Empty<OntologyObjectFilter>(), new OntologyObjectSort("contractValue", OntologyValueKind.Number, true)];
        yield return ["sort date asc nulls last", Array.Empty<OntologyObjectFilter>(), new OntologyObjectSort("submittedOn", OntologyValueKind.Date, false)];
        yield return ["sort text", new[] { F("officeCode", OntologyFilterOperator.Equals, OntologyValueKind.Text, "TK1") },
            new OntologyObjectSort("name", OntologyValueKind.Text, false)];
    }

    [OntologyPostgresFact]
    public async Task The_pushdown_matches_the_reference_evaluator()
    {
        await using var context = Context();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var (tenantId, packId, rows) = await SeedAsync(context);
        var repository = new OntologyObjectRepository(context);

        foreach (var item in Cases())
        {
            var (name, filters, sort) = ((string)item[0], (OntologyObjectFilter[])item[1], (OntologyObjectSort?)item[2]);
            var query = new OntologyObjectQuery(tenantId, packId, "estimateProject", filters, sort, 50);
            var expected = OntologyObjectEvaluator.Apply(rows, row => row.Properties.RootElement, row => row.PrimaryKey, query)
                .Select(row => row.PrimaryKey).ToArray();
            var actual = (await repository.QueryAsync(query, default)).Select(row => row.PrimaryKey).ToArray();
            Assert.True(expected.SequenceEqual(actual), $"{name}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
        }

        var paged = new OntologyObjectQuery(tenantId, packId, "estimateProject", [], null, 2, "P-102");
        Assert.Equal(["P-103", "P-104"], (await repository.QueryAsync(paged, default)).Select(row => row.PrimaryKey));

        var all = new OntologyObjectQuery(tenantId, packId, "estimateProject", [], null, 50);
        foreach (var (function, property, groupBy) in new (OntologyAggregateFunction, string?, string?)[]
        {
            (OntologyAggregateFunction.Count, null, "status"), (OntologyAggregateFunction.Sum, "contractValue", "officeCode"),
            (OntologyAggregateFunction.Average, "contractValue", null), (OntologyAggregateFunction.Max, "contractValue", "status")
        })
        {
            var expected = OntologyObjectEvaluator.Aggregate(rows.Select(row => row.Properties.RootElement), all, function, property, groupBy);
            var actual = await repository.AggregateAsync(all, function, property, groupBy, default);
            Assert.Equal(expected.Select(row => (row.Group, row.Count, Round(row.Value))), actual.Select(row => (row.Group, row.Count, Round(row.Value))));
        }
        await transaction.RollbackAsync();
    }

    [OntologyPostgresFact]
    public async Task Property_names_and_values_are_parameters_not_sql()
    {
        await using var context = Context();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var (tenantId, packId, _) = await SeedAsync(context);
        var repository = new OntologyObjectRepository(context);
        var hostile = "name') OR 1=1 --";

        var result = await repository.QueryAsync(new OntologyObjectQuery(tenantId, packId, "estimateProject",
            [new OntologyObjectFilter(hostile, OntologyFilterOperator.Equals, OntologyValueKind.Text, ["x' OR '1'='1"])], null, 50), default);

        Assert.Empty(result);
        Assert.Equal(7, await context.OntologyObject.CountAsync(item => item.PackId == packId));
        await transaction.RollbackAsync();
    }

    [OntologyPostgresFact]
    public async Task Concurrent_action_edits_to_one_object_commit_once()
    {
        Guid tenantId, packId;
        await using (var setup = Context())
        {
            (tenantId, packId, _) = await SeedAsync(setup);
        }
        try
        {
            await using var first = Context();
            await using var second = Context();
            var a = new OntologyActionRepository(first);
            var b = new OntologyActionRepository(second);
            var left = (await a.GetObjectForUpdateAsync(tenantId, packId, "estimateProject", "P-301", default))!;
            var right = (await b.GetObjectForUpdateAsync(tenantId, packId, "estimateProject", "P-301", default))!;
            left.Properties = JsonDocument.Parse("""{"status":"Submitted"}""");
            left.Version++;
            right.Properties = JsonDocument.Parse("""{"status":"Lost"}""");
            right.Version++;

            Assert.True(await a.TrySaveChangesAsync(default));
            Assert.False(await b.TrySaveChangesAsync(default));
            await using var check = Context();
            var stored = await check.OntologyObject.AsNoTracking().SingleAsync(item => item.PackId == packId && item.PrimaryKey == "P-301");
            Assert.Equal((2, "Submitted"), (stored.Version, stored.Properties.RootElement.GetProperty("status").GetString()));
        }
        finally
        {
            await CleanupAsync(packId);
        }
    }

    [OntologyPostgresFact]
    public async Task The_action_log_pages_newest_first_and_an_entry_is_reverted_once()
    {
        Guid tenantId, packId;
        await using (var setup = Context())
        {
            (tenantId, packId, _) = await SeedAsync(setup);
        }
        try
        {
            await using var context = Context();
            var version = new OntologyPackVersionEntity { TenantId = tenantId, PackId = packId, Number = 1, Status = OntologyPackVersionStatus.Published };
            context.Add(version);
            var entries = Enumerable.Range(0, 3).Select(index => new OntologyActionLogEntryEntity
            {
                TenantId = tenantId,
                PackId = packId,
                VersionId = version.Id,
                ActionType = "submitEstimate",
                Summary = $"entry {index}",
                RequestedByUserId = Guid.NewGuid(),
                CreatedAt = new DateTime(2026, 11, 11, 9, 0, index, DateTimeKind.Utc)
            }).ToArray();
            context.AddRange(entries);
            await context.SaveChangesAsync();
            var repository = new OntologyActionRepository(context);

            var firstPage = await repository.ListLogAsync(tenantId, packId, null, 2, default);
            var nextPage = await repository.ListLogAsync(tenantId, packId, firstPage[^1].Id, 2, default);

            Assert.Equal(["entry 2", "entry 1"], firstPage.Select(entry => entry.Summary));
            Assert.Equal(["entry 0"], nextPage.Select(entry => entry.Summary));
            Revert(repository, entries[0]);
            Assert.True(await repository.TrySaveChangesAsync(default));
            Revert(repository, entries[0]);
            Assert.False(await repository.TrySaveChangesAsync(default));
            Assert.Equal([entries[0].Id], await repository.RevertedAsync(tenantId, entries.Select(entry => entry.Id).ToArray(), default));

            void Revert(OntologyActionRepository target, OntologyActionLogEntryEntity entry) => target.AddLogEntry(new()
            {
                TenantId = tenantId,
                PackId = packId,
                VersionId = version.Id,
                ActionType = entry.ActionType,
                Kind = OntologyActionLogKind.Revert,
                RevertsLogId = entry.Id,
                Summary = "revert",
                RequestedByUserId = Guid.NewGuid()
            });
        }
        finally
        {
            await CleanupAsync(packId);
        }
    }

    // These tests commit, so they remove what they created.
    private static async Task CleanupAsync(Guid packId)
    {
        await using var context = Context();
        await context.OntologyActionLogEntry.Where(item => item.PackId == packId && item.RevertsLogId != null).ExecuteDeleteAsync();
        await context.OntologyActionLogEntry.Where(item => item.PackId == packId).ExecuteDeleteAsync();
        await context.OntologyObject.Where(item => item.PackId == packId).ExecuteDeleteAsync();
        await context.OntologyPackVersion.Where(item => item.PackId == packId).ExecuteDeleteAsync();
        await context.OntologyPack.Where(item => item.Id == packId).ExecuteDeleteAsync();
    }

    private static decimal? Round(decimal? value) => value is { } number ? decimal.Round(number, 6) : null;

    private static async Task<(Guid TenantId, Guid PackId, IReadOnlyList<OntologyObjectEntity> Rows)> SeedAsync(CoreTestDbContext context)
    {
        var tenantId = Guid.NewGuid();
        var pack = new OntologyPackEntity { TenantId = tenantId, ApiName = $"Verify_{Guid.NewGuid():N}", DisplayName = "Verify", CreatedByUserId = Guid.NewGuid() };
        var sheets = Lumora.AI.Platform.Ingestion.TabularDataReader.Read(EstimatesWorkbook.Create(), EstimatesWorkbook.FileName).Value!;
        var indexed = OntologyIndexer.Index(OntologyLanguageTests.ExampleModel(), EstimatesWorkbook.FileName, sheets);
        var rows = indexed.Objects.Where(item => item.ObjectType == "estimateProject").Select(item => new OntologyObjectEntity
        {
            TenantId = tenantId,
            PackId = pack.Id,
            ObjectType = item.ObjectType,
            PrimaryKey = item.PrimaryKey,
            Title = item.Title,
            Properties = JsonSerializer.SerializeToDocument(item.Properties)
        }).ToArray();
        context.Add(pack);
        context.AddRange(rows);
        await context.SaveChangesAsync();
        return (tenantId, pack.Id, rows);
    }
}
