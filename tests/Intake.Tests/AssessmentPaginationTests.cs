using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Intake.Tests;

public sealed partial class SqlServerIntegrationTests
{
    [Test]
    public async Task Keyset_pagination_keeps_original_cohort_across_replica_and_clock_shifts()
    {
        const int seedCount = 37;
        const int pageSize = 7;
        var seed = new List<Guid>(seedCount);
        for (var index = 0; index < seedCount; index++)
        {
            var initial = await SendAsync(_client, HttpMethod.Post, Api, Order($"PAGE-OLD-{index}", "DamagePhoto"));
            Status(initial, HttpStatusCode.Created);
            Assert.That(initial.Created, Is.EqualTo(FixedUtc));
            seed.Add(initial.Id);
        }

        // Every pre-existing item has exactly the same timestamp. The persisted
        // tie-breaker, not incidental return order, defines the newest-first order.
        var expected = await ReadDbAsync(db => db.AssessmentRequests
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenByDescending(order => order.IntakeSeq)
            .Select(order => order.Id).ToArrayAsync());
        Assert.That(expected, Is.EquivalentTo(seed));

        var (peer, _) = await StartHostAsync();
        var seen = new List<Guid>();
        var newIds = new List<Guid>();
        string? cursor = null;
        var count = 0;
        do
        {
            var path = $"{Api}?pageSize={pageSize}";
            if (cursor is not null)
            {
                path += $"&cursor={Uri.EscapeDataString(cursor)}";
            }
            var result = await SendAsync(count % 2 == 0 ? _client : peer, HttpMethod.Get, path);
            Status(result, HttpStatusCode.OK);
            var items = result.Body.GetProperty("items").EnumerateArray().ToArray();
            Assert.That(items, Is.Not.Empty);
            Assert.That(items.Length, Is.AtMost(pageSize));
            seen.AddRange(items.Select(item => item.GetProperty("id").GetGuid()));
            cursor = result.Body.GetProperty("nextCursor").GetString();

            var insertedA = await SendAsync(_client, HttpMethod.Post, Api, Order($"PAGE-NEW-{count}"));
            var insertedB = await SendAsync(_client, HttpMethod.Post, Api, Order($"PAGE-NEW-{count}"), KeyB);
            Status(insertedA, HttpStatusCode.Created);
            Status(insertedB, HttpStatusCode.Created);
            newIds.Add(insertedA.Id);
            if (count >= 3)
            {
                // A late insert with an older timestamp sorts behind the cursor's
                // last row. The seek predicate alone cannot exclude this request.
                Assert.That(insertedA.Created, Is.LessThan(FixedUtc));
            }
            if (++count == 2)
            {
                _clock.Advance(TimeSpan.FromMinutes(1));
            }
            else if (count == 3)
            {
                _clock.Advance(TimeSpan.FromMinutes(-2));
            }
            Assert.That(count, Is.LessThanOrEqualTo((seedCount + pageSize - 1) / pageSize),
                "A pagination walk must terminate rather than repeatedly following a cursor.");
        }
        while (cursor is not null);

        Assert.That(seen, Is.EqualTo(expected));
        var fresh = await SendAsync(peer, HttpMethod.Get, $"{Api}?pageSize=100");
        Status(fresh, HttpStatusCode.OK);
        var freshIds = fresh.Body.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).ToArray();
        Assert.That(freshIds, Is.EquivalentTo(seed.Concat(newIds)));
        Assert.That(fresh.Body.GetProperty("nextCursor").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task List_filters_use_inclusive_from_exclusive_to_and_reject_invalid_or_wrong_scope_cursor()
    {
        var order1 = await SendAsync(_client, HttpMethod.Post, Api, Order("FILTER-01"));
        Status(order1, HttpStatusCode.Created);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var order2 = await SendAsync(_client, HttpMethod.Post, Api, Order("FILTER-02"));
        Status(order2, HttpStatusCode.Created);
        var page = await SendAsync(_client, HttpMethod.Get, $"{Api}?pageSize=1");
        Status(page, HttpStatusCode.OK);
        var cursor = Uri.EscapeDataString(page.Get("nextCursor"));

        var from = Uri.EscapeDataString(order1.Created.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"));
        var to = Uri.EscapeDataString(order2.Created.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"));
        var range = await SendAsync(_client, HttpMethod.Get,
            $"{Api}?status=AwaitingDocuments&route=ManualReview&countryCode=DE&createdFrom={from}&createdTo={to}");
        Status(range, HttpStatusCode.OK);
        var item = range.Body.GetProperty("items").EnumerateArray().Single();
        Assert.That(item.GetProperty("id").GetGuid(), Is.EqualTo(order1.Id));
        Assert.That(item.GetProperty("etag").GetString(), Is.EqualTo(order1.ETag));

        foreach (var filter in new[] { "pageSize=101", "pageSize=0", "countryCode=de", "status=open",
                     "createdFrom=bad-time", "cursor=bad%2Bcursor", $"cursor={cursor}&route=AutomaticReview" })
        {
            Problem(await SendAsync(_client, HttpMethod.Get, $"{Api}?{filter}"), HttpStatusCode.BadRequest, "validation_failed");
        }
        Problem(await SendAsync(_client, HttpMethod.Get, $"{Api}?pageSize=1&cursor={cursor}", key: KeyB),
            HttpStatusCode.BadRequest, "validation_failed");
    }
}
