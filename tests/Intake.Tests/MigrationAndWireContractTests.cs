using System.Net;
using Intake.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NUnit.Framework;

namespace Intake.Tests;

public sealed class MigrationScriptTests
{
    [Test]
    public void Sql_server_migrations_generate_idempotent_schema_and_seed_script_without_connecting()
    {
        // A syntactically valid connection is sufficient; this test never opens it.
        var options = new DbContextOptionsBuilder<IntakeDbContext>()
            .UseSqlServer("Server=127.0.0.1,1;Database=IntakeOffline;Integrated Security=true")
            .Options;
        using var database = new IntakeDbContext(options);
        Assert.That(database.Database.GetMigrations(), Is.EqualTo(new[]
        {
            "20261217000100_InitialSchema", "20261217000200_DemoSeed"
        }));
        var sql = database.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.That(sql, Does.Contain("__EFMigrationsHistory")
            .And.Contain("UX_AssessmentRequests_Corporation_Order")
            .And.Contain("[Version] rowversion")
            .And.Contain("AssessmentAudits")
            .And.Contain("OutboxEvents")
            .And.Contain("receiver:8080/hooks/a")
            .And.Contain("receiver:8080/hooks/b")
            .And.Not.Contain("demo-corporation-a-assessment-2026")
            .And.Not.Contain("demo-corporation-b-assessment-2026"));
    }
}

public sealed partial class SqlServerIntegrationTests
{
    [Test]
    public async Task Raw_body_never_preempts_auth_and_fixed_point_amounts_are_not_rounded()
    {
        var unauthenticated = await SendAsync(_client, HttpMethod.Post, Api, "{", key: null, bodyMediaType: "text/plain");
        Problem(unauthenticated, HttpStatusCode.Unauthorized, "unauthorized");
        foreach (var (amount, accepted) in new (string, bool)[]
                 {
                     ("0", false), ("-1", false), ("1.230", false), ("1e-3", false),
                     ("1.23e0", true), ("0.01", true), ("4200.50", true)
                 })
        {
            var order = $$"""
                {"externalOrderId":"MONEY-{{amount}}","countryCode":"DE","currency":"EUR",
                 "estimatedDamageAmount":{{amount}},"damageType":"Water","incidentDate":"2026-11-18"}
                """;
            var result = await SendAsync(_client, HttpMethod.Post, Api, order);
            if (accepted)
            {
                Status(result, HttpStatusCode.Created);
            }
            else
            {
                Problem(result, HttpStatusCode.BadRequest, "validation_failed");
                Assert.That(result.Body.GetProperty("errors").TryGetProperty("estimatedDamageAmount", out _), Is.True);
            }
        }
        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.EqualTo(3));
    }
}
