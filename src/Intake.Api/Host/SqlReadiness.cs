using Intake.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Intake.Api.Host;

public sealed class SqlReadiness(IServiceScopeFactory scopeFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntakeDbContext>();
        if (string.IsNullOrWhiteSpace(db.Database.GetConnectionString()) ||
            !await db.Database.CanConnectAsync(cancellationToken))
        {
            return HealthCheckResult.Unhealthy("SQL Server is not reachable.");
        }

        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
        return pending.Any()
            ? HealthCheckResult.Unhealthy("Database migration pending.")
            : HealthCheckResult.Healthy();
    }
}
