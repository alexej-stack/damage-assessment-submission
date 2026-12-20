using System.Net;
using Intake.Api.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Intake.Tests;

public sealed partial class SqlServerIntegrationTests
{
    [Test]
    public async Task Sql_unique_order_key_rejects_duplicate_even_when_bypassing_intake()
    {
        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("UNIQUE-SQL-01"));
        Status(created, HttpStatusCode.Created);

        // Insert directly into SQL, bypassing both replay checks and the tenant lock.
        // Use a distinct primary key and sequence to isolate the business-key constraint.
        var failure = Assert.ThrowsAsync<SqlException>(async () =>
            await ReadDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO [dbo].[AssessmentRequests]
                    ([Id], [CorporationId], [IntakeSeq], [Revision], [ExternalOrderId], [CountryCode],
                     [Currency], [EstimatedDamageAmount], [DamageType], [IncidentDate], [IsEmergency],
                     [InitialDocumentsMask], [DocumentsJson], [Status], [Route], [RoutingReason],
                     [CreatedAtUtc], [UpdatedAtUtc])
                SELECT NEWID(), [CorporationId], [IntakeSeq] + 1, [Revision], [ExternalOrderId], [CountryCode],
                       [Currency], [EstimatedDamageAmount], [DamageType], [IncidentDate], [IsEmergency],
                       [InitialDocumentsMask], [DocumentsJson], [Status], [Route], [RoutingReason],
                       [CreatedAtUtc], [UpdatedAtUtc]
                FROM [dbo].[AssessmentRequests] WHERE [Id] = {created.Id};
                """)));
        Assert.That(failure!.Errors.Cast<SqlError>().Any(error =>
            error.Number is 2601 or 2627
            && error.Message.Contains("UX_AssessmentRequests_Corporation_Order", StringComparison.Ordinal)), Is.True);
        var stored = await ReadDbAsync(db => db.AssessmentRequests.AsNoTracking().SingleAsync());
        Assert.That(stored.Id, Is.EqualTo(created.Id));
        Assert.That(stored.ExternalOrderId, Is.EqualTo("UNIQUE-SQL-01"));
    }

    [Test]
    public async Task Create_transaction_rolls_back_request_audit_event_and_watermark_on_outbox_failure()
    {
        await ReadDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE [dbo].[OutboxEvents] ADD CONSTRAINT [CK_RejectCreationForThisTest]
              CHECK ([EventType] <> 'AssessmentRequestCreated');
            """));
        await using (var scope = _hosts[0].Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IAssessmentStore>();
            var tenant = await store.AuthenticateAsync(KeyA, CancellationToken.None)
                ?? throw new AssertionException("Demo tenant was not seeded.");
            var submission = new IntakeSubmission("CREATE-ROLLBACK", "DE", "EUR", 4200.50m,
                "Water", new DateOnly(2026, 11, 18), false, ["Invoice", "DamagePhoto"]);
            var decision = AssessmentRules.Route(submission, tenant);
            Assert.That(await store.GetWatermarkAsync(tenant.CorporationId, CancellationToken.None), Is.Zero);

            var failure = Assert.ThrowsAsync<DbUpdateException>(async () =>
                await store.CreateAsync(tenant, submission, decision, FixedUtc, CancellationToken.None));
            Assert.That(failure!.InnerException, Is.TypeOf<SqlException>());
            var sql = (SqlException)failure.InnerException!;
            Assert.That(sql.Errors.Cast<SqlError>().Any(error => error.Number == 547
                && error.Message.Contains("CK_RejectCreationForThisTest", StringComparison.Ordinal)), Is.True);
        }

        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.Zero);
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.Zero);
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.Zero);
        Assert.That(await ReadDbAsync(db => db.Corporations.Where(row => row.CorporationId == 1)
            .Select(row => row.LastIntakeSeq).SingleAsync()), Is.Zero);

        // A retry after removing the fault is a fresh creation, not a replay.
        await ReadDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE [dbo].[OutboxEvents] DROP CONSTRAINT [CK_RejectCreationForThisTest];
            """));
        var retry = await SendAsync(_client, HttpMethod.Post, Api, Order("CREATE-ROLLBACK", "Invoice", "DamagePhoto"));
        Status(retry, HttpStatusCode.Created);
        var stored = await ReadDbAsync(db => db.AssessmentRequests.AsNoTracking().SingleAsync());
        Assert.That(stored.Id, Is.EqualTo(retry.Id));
        Assert.That(stored.IntakeSeq, Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.Corporations.Where(row => row.CorporationId == 1)
            .Select(row => row.LastIntakeSeq).SingleAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(1));
    }
}
