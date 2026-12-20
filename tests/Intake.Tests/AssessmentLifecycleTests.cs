using System.Net;
using Intake.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Intake.Tests;

public sealed partial class SqlServerIntegrationTests
{
    [Test]
    public async Task Late_documents_change_route_without_reapplying_expert_rules_and_history_is_ordered()
    {
        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("LATE-01"));
        Status(created, HttpStatusCode.Created);
        var path = $"{Api}/{created.Id}";
        var photo = await SendAsync(_client, HttpMethod.Post, $"{path}/documents",
            new { documents = new[] { "DamagePhoto" } }, etag: created.ETag);
        Status(photo, HttpStatusCode.OK);
        Assert.That(photo.Get("status"), Is.EqualTo("AwaitingDocuments"));
        Assert.That(photo.GetArray("missingDocuments"), Is.EqualTo(new[] { "InvoiceOrCostEstimate" }));
        Assert.That(photo.ETag, Is.Not.Null.And.Not.EqualTo(created.ETag));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(1));

        await ReadDbAsync(db => db.CorporationCountries
            .Where(item => item.CorporationId == 1 && item.CountryCode == "DE")
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ExpertThresholdOverride, 1m)));
        var completeDocuments = await SendAsync(_client, HttpMethod.Post, $"{path}/documents",
            new { documents = new[] { "Invoice" } }, etag: photo.ETag);
        Status(completeDocuments, HttpStatusCode.OK);
        Assert.That(completeDocuments.Get("status"), Is.EqualTo("Open"));
        Assert.That(completeDocuments.Get("route"), Is.EqualTo("AutomaticReview"));
        Assert.That(completeDocuments.Get("routingReason"), Is.EqualTo("LateDocumentsCompleted"));
        Assert.That(completeDocuments.GetArray("missingDocuments"), Is.Empty);

        var started = await SendAsync(_client, HttpMethod.Post, $"{path}/transitions",
            new { action = "Start" }, etag: completeDocuments.ETag);
        Status(started, HttpStatusCode.OK);
        var completed = await SendAsync(_client, HttpMethod.Post, $"{path}/transitions",
            new { action = "Complete" }, etag: started.ETag);
        Status(completed, HttpStatusCode.OK);
        Assert.That(completed.Get("status"), Is.EqualTo("Completed"));

        var history = await SendAsync(_client, HttpMethod.Get, $"{path}/history");
        Status(history, HttpStatusCode.OK);
        var triggers = history.Body.EnumerateArray().Select(entry => entry.GetProperty("trigger").GetString()).ToArray();
        Assert.That(triggers, Is.EqualTo(new[] { "Created", "DocumentsAdded", "DocumentsAdded", "Start", "Complete" }));
        var audit = await ReadDbAsync(db => db.AssessmentAudits.AsNoTracking().OrderBy(entry => entry.Revision).ToArrayAsync());
        Assert.That(audit.Select(entry => entry.OccurredAtUtc).Distinct().Count(), Is.EqualTo(1));
        Assert.That(audit[0].RouteBefore, Is.Null);
        Assert.That(audit[0].StatusBefore, Is.Null);
        Assert.That(audit[2].RouteBefore, Is.EqualTo("ManualReview"));
        Assert.That(audit[2].RouteAfter, Is.EqualTo("AutomaticReview"));
        Assert.That(audit[4].StatusAfter, Is.EqualTo("Completed"));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(4));

        var underNewRules = await SendAsync(_client, HttpMethod.Post, Api, Order("LATE-02"));
        Status(underNewRules, HttpStatusCode.Created);
        Assert.That(underNewRules.Get("route"), Is.EqualTo("ExpertReview"));
        await ReadDbAsync(db => db.CorporationCountries
            .Where(item => item.CorporationId == 1 && item.CountryCode == "DE")
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsEnabled, false)));
        Problem(await SendAsync(_client, HttpMethod.Post, Api, Order("LATE-01")),
            HttpStatusCode.BadRequest, "validation_failed");
        var stillReadable = await SendAsync(_client, HttpMethod.Get, path);
        Status(stillReadable, HttpStatusCode.OK);
        Assert.That(stillReadable.Get("route"), Is.EqualTo("AutomaticReview"));
    }

    [Test]
    public async Task Mutation_errors_follow_auth_scope_preconditions_body_and_state_order()
    {
        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("PRECEDENCE-01"));
        Status(created, HttpStatusCode.Created);
        var path = $"{Api}/{created.Id}";
        var cancelled = await SendAsync(_client, HttpMethod.Post, $"{path}/transitions",
            new { action = "Cancel" }, etag: created.ETag);
        Status(cancelled, HttpStatusCode.OK);

        const HttpStatusCode required = (HttpStatusCode)428;
        var transitions = $"{path}/transitions";
        Problem(await SendAsync(_client, HttpMethod.Post, transitions, "{", key: null),
            HttpStatusCode.Unauthorized, "unauthorized");
        Problem(await SendAsync(_client, HttpMethod.Post, transitions, "{", key: KeyB),
            HttpStatusCode.NotFound, "not_found");
        Problem(await SendAsync(_client, HttpMethod.Post, transitions, "{"),
            required, "if_match_required");
        Problem(await SendAsync(_client, HttpMethod.Post, transitions, "{", etag: created.ETag),
            HttpStatusCode.PreconditionFailed, "precondition_failed");
        Problem(await SendAsync(_client, HttpMethod.Post, transitions, "{", etag: cancelled.ETag),
            HttpStatusCode.BadRequest, "validation_failed");
        Problem(await SendAsync(_client, HttpMethod.Post, transitions, new { action = "Restart" }, etag: cancelled.ETag),
            HttpStatusCode.BadRequest, "validation_failed");
        var conflict = await SendAsync(_client, HttpMethod.Post, transitions, new { action = "Start" }, etag: cancelled.ETag);
        Problem(conflict, HttpStatusCode.Conflict, "state_conflict");
        Assert.That(conflict.Get("currentStatus"), Is.EqualTo("Cancelled"));
        Assert.That(conflict.Get("attemptedTrigger"), Is.EqualTo("Start"));

        Problem(await SendAsync(_client, HttpMethod.Post, $"{path}/documents",
                new { documents = new[] { "Other" } }, etag: cancelled.ETag),
            HttpStatusCode.Conflict, "state_conflict");
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(2));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(2));
    }

    [Test]
    public async Task Sql_compare_and_swap_rejects_a_stale_snapshot_from_an_independent_store_scope()
    {
        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("CAS-SQL-01", "Invoice", "DamagePhoto"));
        Status(created, HttpStatusCode.Created);

        await using var winnerScope = _hosts[0].Services.CreateAsyncScope();
        await using var loserScope = _hosts[0].Services.CreateAsyncScope();
        var winnerStore = winnerScope.ServiceProvider.GetRequiredService<IAssessmentStore>();
        var loserStore = loserScope.ServiceProvider.GetRequiredService<IAssessmentStore>();
        Assert.That(loserStore, Is.Not.SameAs(winnerStore));

        // Both stores read and prepare their changes before either writes. Bypass the
        // HTTP precondition check so the second write must exercise the SQL CAS.
        var winnerSnapshot = await winnerStore.GetAsync(1, created.Id, CancellationToken.None)
            ?? throw new AssertionException("First store could not read the created assessment.");
        var loserSnapshot = await loserStore.GetAsync(1, created.Id, CancellationToken.None)
            ?? throw new AssertionException("Second store could not read the created assessment.");
        Assert.That(loserSnapshot.Version, Is.EqualTo(winnerSnapshot.Version));
        Assert.That(winnerSnapshot.Revision, Is.EqualTo(1));
        Assert.That(loserSnapshot.Revision, Is.EqualTo(1));
        var start = AssessmentRules.Transition(winnerSnapshot, AssessmentRules.Start);
        var cancel = AssessmentRules.Transition(loserSnapshot, AssessmentRules.Cancel);
        Assert.That(start, Is.Not.Null);
        Assert.That(cancel, Is.Not.Null);

        var winner = await winnerStore.UpdateAsync(winnerSnapshot, start!, FixedUtc.AddSeconds(1), CancellationToken.None);
        Assert.That(winner, Is.Not.Null);
        Assert.That(winner!.Status, Is.EqualTo("InReview"));
        Assert.That(winner.Revision, Is.EqualTo(2));
        Assert.That(winner.Version, Is.Not.EqualTo(winnerSnapshot.Version));
        var loser = await loserStore.UpdateAsync(loserSnapshot, cancel!, FixedUtc.AddSeconds(2), CancellationToken.None);
        Assert.That(loser, Is.Null);

        var stored = await ReadDbAsync(db => db.AssessmentRequests.AsNoTracking().SingleAsync());
        Assert.That(stored.Id, Is.EqualTo(created.Id));
        Assert.That(stored.Status, Is.EqualTo("InReview"));
        Assert.That(stored.Revision, Is.EqualTo(2));
        Assert.That(stored.Version, Is.EqualTo(winner.Version));
        Assert.That(stored.UpdatedAtUtc, Is.EqualTo(FixedUtc.UtcDateTime.AddSeconds(1)));
        var audits = await ReadDbAsync(db => db.AssessmentAudits.AsNoTracking().OrderBy(row => row.Revision).ToArrayAsync());
        Assert.That(audits.Select(row => row.Trigger), Is.EqualTo(new[] { "Created", "Start" }));
        Assert.That(audits.Select(row => row.StatusAfter), Is.EqualTo(new[] { "Open", "InReview" }));
        var events = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().OrderBy(row => row.Revision).ToArrayAsync());
        Assert.That(events.Select(row => row.Revision), Is.EqualTo(new[] { 1L, 2L }));
        Assert.That(events.Select(row => row.EventType), Is.EqualTo(new[]
        {
            "AssessmentRequestCreated", "AssessmentRequestStatusChanged"
        }));
    }

    [Test]
    public async Task Parallel_transitions_using_same_etag_yield_one_success_and_no_duplicate_audit_event()
    {
        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("CAS-01", "Invoice", "DamagePhoto"));
        Status(created, HttpStatusCode.Created);
        var (peer, _) = await StartHostAsync();
        var path = $"{Api}/{created.Id}";
        var result = await RaceAsync(2, index => SendAsync(index == 0 ? _client : peer,
            HttpMethod.Post, $"{path}/transitions", new { action = index == 0 ? "Start" : "Cancel" }, etag: created.ETag));

        Assert.That(result.Select(response => response.Status), Is.EquivalentTo(new[]
        {
            HttpStatusCode.OK, HttpStatusCode.PreconditionFailed
        }), string.Join(Environment.NewLine, result.Select(response => response.Raw)));
        var winner = result.Single(response => response.Status == HttpStatusCode.OK);
        var loser = result.Single(response => response.Status == HttpStatusCode.PreconditionFailed);
        Problem(loser, HttpStatusCode.PreconditionFailed, "precondition_failed");
        Assert.That(winner.ETag, Is.Not.Null.And.Not.EqualTo(created.ETag));
        var stored = await SendAsync(_client, HttpMethod.Get, path);
        Status(stored, HttpStatusCode.OK);
        Assert.That(stored.Get("status"), Is.EqualTo(winner.Get("status")));
        Assert.That(stored.ETag, Is.EqualTo(winner.ETag));
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(2));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(2));
    }

    [Test]
    public async Task Concurrent_document_attachments_share_version_and_limit_counts_duplicates()
    {
        var existing = Enumerable.Repeat("Other", 17).Concat(["DamagePhoto", "Invoice"]).ToArray();
        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("CAS-DOCS-01", existing));
        Status(created, HttpStatusCode.Created);
        var (peer, _) = await StartHostAsync();
        var path = $"{Api}/{created.Id}/documents";
        var results = await RaceAsync(2, index => SendAsync(index == 0 ? _client : peer,
            HttpMethod.Post, path, new { documents = new[] { "Other" } }, etag: created.ETag));
        Assert.That(results.Select(response => response.Status), Is.EquivalentTo(new[]
        {
            HttpStatusCode.OK, HttpStatusCode.PreconditionFailed
        }));
        var winner = results.Single(response => response.Status == HttpStatusCode.OK);
        Assert.That(winner.GetArray("documents"), Has.Length.EqualTo(20));
        Assert.That(winner.Get("route"), Is.EqualTo("AutomaticReview"));
        var over = await SendAsync(_client, HttpMethod.Post, path,
            new { documents = new[] { "Other" } }, etag: winner.ETag);
        Problem(over, HttpStatusCode.BadRequest, "validation_failed");
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(2));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(1));
    }
}
