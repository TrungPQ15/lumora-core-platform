using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lumora.Core.Tests;

// An isolated in-memory CoreTestDbContext; jsonb columns are stored as text because the provider has no JSON type.
internal static class InMemoryAppDb
{
    // One root, so contexts with different options (warnings) still see the same named database.
    private static readonly InMemoryDatabaseRoot SharedRoot = new();

    // ignoreTransactions: for services that open a transaction, which the in-memory provider cannot honor.
    public static CoreTestDbContext Create(bool ignoreTransactions = false) =>
        Create(Guid.NewGuid().ToString(), ignoreTransactions);

    // A named database: contexts created with the same name share data (one context per scope or thread).
    public static CoreTestDbContext Create(string databaseName, bool ignoreTransactions = false, params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<CoreTestDbContext>().UseInMemoryDatabase(databaseName, SharedRoot);
        if (interceptors.Length > 0) options.AddInterceptors(interceptors);
        if (ignoreTransactions)
            options.ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));
        return new JsonAsTextDb(options.Options);
    }

    private sealed class JsonAsTextDb(DbContextOptions<CoreTestDbContext> options) : CoreTestDbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
            builder.Properties<JsonDocument>().HaveConversion<JsonDocumentConverter>();
    }

    private sealed class JsonDocumentConverter() : ValueConverter<JsonDocument, string>(
        value => value.RootElement.GetRawText(),
        value => JsonDocument.Parse(value, new JsonDocumentOptions()));
}
