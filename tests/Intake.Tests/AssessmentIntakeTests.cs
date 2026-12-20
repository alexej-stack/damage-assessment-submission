using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Intake.Tests;

public sealed partial class SqlServerIntegrationTests
{
    [TestCase("A", "DE", "EUR", 9999.99, "Water", false, "AutomaticReview", "RequiredDocumentsPresent")]
    [TestCase("A", "DE", "EUR", 10000, "Water", false, "ExpertReview", "ThresholdReached")]
    [TestCase("B", "DE", "EUR", 4999.99, "Water", false, "AutomaticReview", "RequiredDocumentsPresent")]
    [TestCase("B", "DE", "EUR", 5000, "Water", false, "ExpertReview", "ThresholdReached")]
    [TestCase("A", "DE", "EUR", 5000, "Water", false, "AutomaticReview", "RequiredDocumentsPresent")]
    [TestCase("A", "AU", "AUD", 12000, "Water", false, "ExpertReview", "ThresholdReached")]
    [TestCase("A", "US", "USD", 15000, "Water", false, "ExpertReview", "ThresholdReached")]
    [TestCase("A", "DE", "EUR", 4200, "Fire", false, "ExpertReview", "AlwaysExpertDamageType")]
    [TestCase("B", "DE", "EUR", 4200, "Storm", false, "ExpertReview", "AlwaysExpertDamageType")]
    [TestCase("A", "DE", "EUR", 4200, "Storm", false, "AutomaticReview", "RequiredDocumentsPresent")]
    [TestCase("B", "DE", "EUR", 7000, "Fire", true, "ExpertReview", "Emergency")]
    [TestCase("B", "DE", "EUR", 7000, "Fire", false, "ExpertReview", "ThresholdReached")]
    public async Task Routing_uses_the_first_matching_rule_and_tenant_configuration(
        string corporation, string country, string currency, double amount, string damageType,
        bool isEmergency, string route, string reason)
    {
        var order = Order("ROUTE-01", "CostEstimate", "DamagePhoto");
        order["countryCode"] = country;
        order["currency"] = currency;
        order["estimatedDamageAmount"] = (decimal)amount;
        order["isEmergency"] = isEmergency;
        order["damageType"] = damageType;
        var result = await SendAsync(_client, HttpMethod.Post, Api, order, corporation == "A" ? KeyA : KeyB);

        Status(result, HttpStatusCode.Created);
        Assert.That(result.Get("route"), Is.EqualTo(route));
        Assert.That(result.Get("routingReason"), Is.EqualTo(reason));
        Assert.That(result.Get("status"), Is.EqualTo("Open"));
        Assert.That(result.GetArray("missingDocuments"), Is.Empty);
    }

    [Test]
    public async Task Manual_route_reports_each_possible_missing_document_set_in_order()
    {
        var examples = new (string[] Documents, string[] Missing)[]
        {
            ([], ["DamagePhoto", "InvoiceOrCostEstimate"]),
            (["DamagePhoto"], ["InvoiceOrCostEstimate"]),
            (["Invoice"], ["DamagePhoto"])
        };

        for (var index = 0; index < examples.Length; index++)
        {
            var (documents, missing) = examples[index];
            var result = await SendAsync(_client, HttpMethod.Post, Api, Order($"MISSING-{index}", documents));
            Status(result, HttpStatusCode.Created);
            Assert.That(result.Get("route"), Is.EqualTo("ManualReview"));
            Assert.That(result.Get("routingReason"), Is.EqualTo("MissingRequiredDocuments"));
            Assert.That(result.Get("status"), Is.EqualTo("AwaitingDocuments"));
            Assert.That(result.GetArray("missingDocuments"), Is.EqualTo(missing));
        }
    }

    [Test]
    public async Task Validation_aggregates_fields_and_malformed_json_uses_the_same_problem_shape()
    {
        var order = Order(" ", "BadDocument");
        order["incidentDate"] = "2026-12-02";
        order["estimatedDamageAmount"] = "4.20";
        order["damageType"] = "water";
        order["isEmergency"] = 1;

        var invalid = await SendAsync(_client, HttpMethod.Post, Api, order);
        Problem(invalid, HttpStatusCode.BadRequest, "validation_failed");
        var errors = invalid.Body.GetProperty("errors").EnumerateObject().Select(field => field.Name).ToArray();
        Assert.That(errors, Does.Contain("externalOrderId")
            .And.Contain("estimatedDamageAmount")
            .And.Contain("damageType")
            .And.Contain("incidentDate")
            .And.Contain("isEmergency"));
        Assert.That(errors.Any(name => name.StartsWith("documents", StringComparison.Ordinal)), Is.True);

        var malformed = await SendAsync(_client, HttpMethod.Post, Api, """{"incidentDate":""");
        Problem(malformed, HttpStatusCode.BadRequest, "validation_failed");
        Assert.That(malformed.Body.GetProperty("errors").TryGetProperty("$", out _), Is.True);
        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.Zero);
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.Zero);
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.Zero);
    }

    [Test]
    public async Task Malformed_property_name_returns_validation_problem_without_writes()
    {
        var response = await SendAsync(_client, HttpMethod.Post, Api,
            """{"\uD800":null,"externalOrderId":"INVALID-NAME"}""");
        Problem(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.That(response.Body.GetProperty("errors").TryGetProperty("$", out _), Is.True);
        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.Zero);

        var created = await SendAsync(_client, HttpMethod.Post, Api, Order("VALID-NAME"));
        Status(created, HttpStatusCode.Created);
        var malformedMutation = await SendAsync(_client, HttpMethod.Post, $"{Api}/{created.Id}/documents",
            """{"\uD800":null,"documents":["Invoice"]}""", etag: created.ETag);
        Problem(malformedMutation, HttpStatusCode.BadRequest, "validation_failed");
        Assert.That(malformedMutation.Body.GetProperty("errors").TryGetProperty("$", out _), Is.True);
        var current = await SendAsync(_client, HttpMethod.Get, $"{Api}/{created.Id}");
        Assert.That(current.ETag, Is.EqualTo(created.ETag));
    }

    [Test]
    public async Task Oversized_request_body_preserves_client_error_status()
    {
        var (client, _) = await StartHostAsync(services =>
            services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
                options.Limits.MaxRequestBodySize = 1024));
        // Kestrel may close a connection after rejecting an unread oversized body.
        // Do not reuse that connection for the next independent request.
        client.DefaultRequestHeaders.ConnectionClose = true;
        client.DefaultRequestHeaders.ExpectContinue = true;
        var oversized = "{\"externalOrderId\":\"" + new string('a', 2048) + "\"}";
        Problem(await SendAsync(client, HttpMethod.Post, Api, oversized, key: null),
            HttpStatusCode.Unauthorized, "unauthorized");
        var response = await SendAsync(client, HttpMethod.Post, Api, oversized);
        Problem(response, HttpStatusCode.RequestEntityTooLarge, "request_body_too_large");
        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.Zero);

        var created = await SendAsync(client, HttpMethod.Post, Api, Order("VALID-SIZE"));
        Status(created, HttpStatusCode.Created);
        var oversizedMutation = "{\"documents\":[\"" + new string('a', 2048) + "\"]}";
        Problem(await SendAsync(client, HttpMethod.Post, $"{Api}/{created.Id}/documents", oversizedMutation),
            (HttpStatusCode)428, "if_match_required");
        Problem(await SendAsync(client, HttpMethod.Post, $"{Api}/{created.Id}/documents", oversizedMutation,
            etag: created.ETag), HttpStatusCode.RequestEntityTooLarge, "request_body_too_large");
        var current = await SendAsync(client, HttpMethod.Get, $"{Api}/{created.Id}");
        Assert.That(current.ETag, Is.EqualTo(created.ETag));
    }

    [TestCase("2023-11-30", false)]
    [TestCase("2023-12-01", true)]
    [TestCase("2026-12-01", true)]
    [TestCase("2026-12-02", false)]
    [TestCase("2026-02-29", false)]
    [TestCase("2026-12-01T00:00:00Z", false)]
    public async Task Incident_date_uses_calendar_bounds_from_injected_utc(string date, bool accepted)
    {
        var order = Order("DATE-01");
        order["incidentDate"] = date;
        var result = await SendAsync(_client, HttpMethod.Post, Api, order);
        if (accepted)
        {
            Status(result, HttpStatusCode.Created);
        }
        else
        {
            Problem(result, HttpStatusCode.BadRequest, "validation_failed");
            Assert.That(result.Body.GetProperty("errors").TryGetProperty("incidentDate", out _), Is.True);
        }
    }

    [Test]
    public async Task Idempotency_validates_first_and_returns_current_state_using_original_normalization()
    {
        var first = await SendAsync(_client, HttpMethod.Post, Api, """
            {"externalOrderId":" RePlaY-01 ","countryCode":"DE","currency":"EUR",
             "estimatedDamageAmount":4200.50,"damageType":"Water","incidentDate":"2026-11-18",
             "documents":["Invoice","DamagePhoto","Invoice"],"unknownField":{"ok":true}}
            """);
        Status(first, HttpStatusCode.Created);
        Assert.That(first.Location, Is.EqualTo($"{Api}/{first.Id}"));
        Assert.That(first.ETag, Is.Not.Null.And.Not.Empty);

        var started = await SendAsync(_client, HttpMethod.Post, $"{Api}/{first.Id}/transitions",
            new { action = "Start" }, etag: first.ETag);
        Status(started, HttpStatusCode.OK);
        var added = await SendAsync(_client, HttpMethod.Post, $"{Api}/{first.Id}/documents",
            new { documents = new[] { "Other" } }, etag: started.ETag);
        Status(added, HttpStatusCode.OK);

        var equivalent = await SendAsync(_client, HttpMethod.Post, Api, """
            {"externalOrderId":"RePlaY-01","countryCode":"DE","currency":"EUR",
             "estimatedDamageAmount":4200.5,"damageType":"Water","incidentDate":"2026-11-18",
             "isEmergency":null,"documents":["DamagePhoto","Invoice"]}
            """);
        Status(equivalent, HttpStatusCode.OK);
        Assert.That(equivalent.Id, Is.EqualTo(first.Id));
        Assert.That(equivalent.Get("externalOrderId"), Is.EqualTo("RePlaY-01"));
        Assert.That(equivalent.Created, Is.EqualTo(first.Created));
        Assert.That(equivalent.Get("status"), Is.EqualTo("InReview"));
        Assert.That(equivalent.GetArray("documents"), Does.Contain("Other"));
        Assert.That(equivalent.ETag, Is.EqualTo(added.ETag).And.Not.EqualTo(first.ETag));

        var changed = await SendAsync(_client, HttpMethod.Post, Api,
            Order("RePlaY-01", "DamagePhoto", "Invoice", "Other"));
        Problem(changed, HttpStatusCode.Conflict, "external_order_conflict");
        Assert.That(changed.Get("externalOrderId"), Is.EqualTo("RePlaY-01"));

        var invalidOrder = Order("RePlaY-01");
        invalidOrder["estimatedDamageAmount"] = 0;
        var invalidRepeat = await SendAsync(_client, HttpMethod.Post, Api, invalidOrder);
        Problem(invalidRepeat, HttpStatusCode.BadRequest, "validation_failed");
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(3));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(2));

        var distinctCase = await SendAsync(_client, HttpMethod.Post, Api, Order("replay-01", "Invoice", "DamagePhoto"));
        Status(distinctCase, HttpStatusCode.Created);
        Assert.That(distinctCase.Id, Is.Not.EqualTo(first.Id));
    }

    [Test]
    public async Task Tenant_key_precedes_parsing_and_same_external_id_does_not_cross_tenant()
    {
        foreach (var key in new[] { null, "invalid-test-key" })
        {
            Problem(await SendAsync(_client, HttpMethod.Post, Api, "{", key),
                HttpStatusCode.Unauthorized, "unauthorized");
        }
        var a = await SendAsync(_client, HttpMethod.Post, Api, Order("SHARED-01"), KeyA);
        var b = await SendAsync(_client, HttpMethod.Post, Api, Order("SHARED-01"), KeyB);
        Status(a, HttpStatusCode.Created);
        Status(b, HttpStatusCode.Created);
        Assert.That(a.Id, Is.Not.EqualTo(b.Id));

        foreach (var suffix in new[] { "", "/history" })
        {
            Problem(await SendAsync(_client, HttpMethod.Get, $"{Api}/{b.Id}{suffix}"),
                HttpStatusCode.NotFound, "not_found");
        }
        foreach (var suffix in new[] { "/documents", "/transitions" })
        {
            Problem(await SendAsync(_client, HttpMethod.Post, $"{Api}/{b.Id}{suffix}", "{"),
                HttpStatusCode.NotFound, "not_found");
        }
        var list = await SendAsync(_client, HttpMethod.Get, Api);
        Status(list, HttpStatusCode.OK);
        Assert.That(list.Body.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).ToArray(), Is.EqualTo(new[] { a.Id }));
    }

    [Test]
    public async Task Parallel_identical_submissions_yield_one_created_one_row_one_audit_and_one_event()
    {
        var (peer, _) = await StartHostAsync();
        var results = await RaceAsync(32, index => SendAsync(index % 2 == 0 ? _client : peer,
            HttpMethod.Post, Api, Order("PARALLEL-01", "Invoice", "DamagePhoto")));
        Assert.That(results.Count(result => result.Status == HttpStatusCode.Created), Is.EqualTo(1));
        Assert.That(results.Count(result => result.Status == HttpStatusCode.OK), Is.EqualTo(31),
            string.Join(Environment.NewLine, results.Where(r => (int)r.Status >= 400).Select(r => r.Raw)));
        Assert.That(results.Select(result => result.Id).Distinct().Count(), Is.EqualTo(1));
        Assert.That(results.Select(result => result.ETag).Distinct().Count(), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(1));
    }

    [Test]
    public async Task Concurrent_conflicting_submissions_do_not_overwrite_winner()
    {
        var (peer, _) = await StartHostAsync();
        var orders = new[]
        {
            Order("PARALLEL-CONFLICT-01", "Invoice", "DamagePhoto"),
            Order("PARALLEL-CONFLICT-01", "DamagePhoto")
        };
        var results = await RaceAsync(16, index => SendAsync(index % 2 == 0 ? _client : peer,
            HttpMethod.Post, Api, orders[index % 2]));
        Assert.That(results.Count(result => result.Status == HttpStatusCode.Created), Is.EqualTo(1));
        Assert.That(results.Count(result => result.Status == HttpStatusCode.OK), Is.EqualTo(7));
        Assert.That(results.Count(result => result.Status == HttpStatusCode.Conflict), Is.EqualTo(8));
        Assert.That(await ReadDbAsync(db => db.AssessmentRequests.CountAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(1));
    }
}
