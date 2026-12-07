using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Diagnostics;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Api.Health;

public sealed class DatabaseHealthCheck(
  IServiceScopeFactory scopeFactory,
  ILogger<DatabaseHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
      HealthCheckContext context,
      CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);

            return canConnect
              ? HealthCheckResult.Healthy()
              : HealthCheckResult.Unhealthy("Database is unavailable.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
              exception,
              "Operation {Operation} failed in {Component}. TraceId={TraceId}, HealthCheck={HealthCheck}, ErrorType={ErrorType}, ErrorMessage={ErrorMessage}",
              "CheckDatabaseHealth",
              nameof(DatabaseHealthCheck),
              Activity.Current?.TraceId.ToString(),
              context.Registration.Name,
              exception.GetType().Name,
              "Database connectivity check failed.");

            return HealthCheckResult.Unhealthy("Database is unavailable.");
        }
    }
}
