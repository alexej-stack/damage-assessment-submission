using Intake.Api.Api;
using Intake.Api.Domain;
using Intake.Api.Host;
using Intake.Api.Notifications;
using Intake.Api.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Intake.Api;

public static class IntakeApp
{
    public static WebApplication Build(
        string[] args,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

        var connectionString = builder.Configuration.GetConnectionString("IntakeDb");
        // Validate configuration before building the host; use one process-local key
        // when no shared signing key is supplied.
        builder.Services.AddSingleton(new CursorCodec(builder.Configuration));

        builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddDbContext<IntakeDbContext>(options =>
            options.UseSqlServer(connectionString));
        builder.Services.AddScoped<IAssessmentStore, SqlAssessmentStore>();
        builder.Services.AddIntakeApi();
        builder.Services.AddOpenApi();
        builder.Services.AddHealthChecks().AddCheck<SqlReadiness>("sql");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            builder.Services.AddIntakeNotifications(builder.Configuration);
        }

        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseIntakeApiDiagnostics();
        app.MapIntakeApi();
        app.MapOpenApi();
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/ready", new HealthCheckOptions { ResponseWriter = IntakeEndpoints.WriteReadinessAsync });
        return app;
    }

    public static async Task MigrateAsync(string[] args)
    {
        await using var app = Build(args);
        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("IntakeDb")))
        {
            throw new InvalidOperationException("Set ConnectionStrings:IntakeDb before migrating.");
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntakeDbContext>();
        await db.Database.MigrateAsync();
    }
}
