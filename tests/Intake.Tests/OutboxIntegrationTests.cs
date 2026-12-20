using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Intake.Api.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Intake.Tests;

public sealed partial class SqlServerIntegrationTests
{
    [Test]
    public async Task Outbox_stores_event_with_order_and_retries_same_id_after_persisted_delay()
    {
        var orders = await SendAsync(_client, HttpMethod.Post, Api, Order("EVT-01"));
        Status(orders, HttpStatusCode.Created);
        var original = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().SingleAsync());
        Assert.That(original.RequestId, Is.EqualTo(orders.Id));
        Assert.That(original.EventType, Is.EqualTo("AssessmentRequestCreated"));
        Assert.That(original.State, Is.EqualTo("Pending"));
        Assert.That(original.NextAttemptAtUtc, Is.EqualTo(FixedUtc.UtcDateTime));

        var received = new ConcurrentQueue<WebhookCall>();
        var attempts = 0;
        var worker = await StartWorkerAsync(async (request, token) =>
        {
            received.Enqueue(await ReadWebhookAsync(request, token));
            return Interlocked.Increment(ref attempts) == 1
                ? HttpStatusCode.ServiceUnavailable
                : HttpStatusCode.NoContent;
        });

        Assert.That(await worker.TryDispatchOneAsync(1), Is.True);
        var pending = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().SingleAsync());
        Assert.That(pending.State, Is.EqualTo("Pending"));
        Assert.That(pending.FailureCount, Is.EqualTo(1));
        Assert.That(pending.LastErrorCode, Is.EqualTo("http_503"));
        Assert.That(pending.NextAttemptAtUtc, Is.EqualTo(FixedUtc.UtcDateTime.AddSeconds(2)));
        Assert.That(await worker.TryDispatchOneAsync(1), Is.False);
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.That(await worker.TryDispatchOneAsync(1), Is.True);
        Assert.That(await worker.TryDispatchOneAsync(1), Is.False);

        var calls = received.ToArray();
        Assert.That(calls, Has.Length.EqualTo(2));
        Assert.That(calls.Select(call => call.EventId), Is.All.EqualTo(original.EventId));
        Assert.That(calls.Select(call => call.RequestId), Is.All.EqualTo(orders.Id));
        Assert.That(calls.Select(call => call.Path), Is.All.EqualTo("/hooks/a"));
        Assert.That(calls.Select(call => call.Payload), Is.All.EqualTo(original.PayloadJson));
        var stored = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().SingleAsync());
        Assert.That(stored.State, Is.EqualTo("Delivered"));
        Assert.That(stored.FailureCount, Is.EqualTo(1));
        Assert.That(stored.DeliveredAtUtc, Is.EqualTo(_clock.GetUtcNow().UtcDateTime));
        Assert.That(stored.LeaseToken, Is.Null);
    }

    [Test]
    public async Task Outbox_transaction_rolls_back_state_audit_and_event_on_write_failure()
    {
        var original = await SendAsync(_client, HttpMethod.Post, Api, Order("EVT-ROLLBACK", "Invoice", "DamagePhoto"));
        Status(original, HttpStatusCode.Created);
        await ReadDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE [dbo].[OutboxEvents] ADD CONSTRAINT [CK_RejectTransitionForThisTest]
              CHECK ([EventType] <> 'AssessmentRequestStatusChanged');
            """));
        var result = await SendAsync(_client, HttpMethod.Post, $"{Api}/{original.Id}/transitions",
            new { action = "Start" }, etag: original.ETag);
        Status(result, HttpStatusCode.InternalServerError);

        var after = await SendAsync(_client, HttpMethod.Get, $"{Api}/{original.Id}");
        Status(after, HttpStatusCode.OK);
        Assert.That(after.Get("status"), Is.EqualTo("Open"));
        Assert.That(after.ETag, Is.EqualTo(original.ETag));
        Assert.That(await ReadDbAsync(db => db.AssessmentAudits.CountAsync()), Is.EqualTo(1));
        Assert.That(await ReadDbAsync(db => db.OutboxEvents.CountAsync()), Is.EqualTo(1));
    }

    [Test]
    public async Task Outbox_stops_after_five_failures_and_not_applicable_never_calls_http()
    {
        await ReadDbAsync(db => db.Corporations.Where(corporation => corporation.CorporationId == 2)
            .ExecuteUpdateAsync(setters => setters.SetProperty(corporation => corporation.WebhookUrl, (string?)null)));
        var a = await SendAsync(_client, HttpMethod.Post, Api, Order("EVT-FAIL"), KeyA);
        var b = await SendAsync(_client, HttpMethod.Post, Api, Order("EVT-OFF"), KeyB);
        Status(a, HttpStatusCode.Created);
        Status(b, HttpStatusCode.Created);
        var calls = 0;
        var worker = await StartWorkerAsync((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(HttpStatusCode.TemporaryRedirect);
        });

        Assert.That(await worker.TryDispatchOneAsync(2), Is.False);
        Assert.That(calls, Is.Zero);
        for (var failure = 1; failure <= 5; failure++)
        {
            Assert.That(await worker.TryDispatchOneAsync(1), Is.True);
            var expected = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().SingleAsync(row => row.RequestId == a.Id));
            Assert.That(expected.FailureCount, Is.EqualTo(failure));
            Assert.That(expected.LastErrorCode, Is.EqualTo("http_307"));
            Assert.That(await worker.TryDispatchOneAsync(1), Is.False);
            if (failure < 5)
            {
                var delay = TimeSpan.FromSeconds(1 << failure);
                Assert.That(expected.State, Is.EqualTo("Pending"));
                Assert.That(expected.NextAttemptAtUtc, Is.EqualTo(_clock.GetUtcNow().UtcDateTime.Add(delay)));
                _clock.Advance(delay);
            }
            else
            {
                Assert.That(expected.State, Is.EqualTo("Failed"));
                Assert.That(expected.NextAttemptAtUtc, Is.Null);
            }
        }

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.That(await worker.TryDispatchOneAsync(1), Is.False);
        Assert.That(calls, Is.EqualTo(5));
        var disabled = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().SingleAsync(row => row.RequestId == b.Id));
        Assert.That(disabled.State, Is.EqualTo("NotApplicable"));
        Assert.That(disabled.FailureCount, Is.Zero);
    }

    [Test]
    public async Task Outbox_two_dispatchers_respect_live_lease_and_recover_interrupted_delivery()
    {
        var a = await SendAsync(_client, HttpMethod.Post, Api, Order("EVT-LEASE"), KeyA);
        var b = await SendAsync(_client, HttpMethod.Post, Api, Order("EVT-NOT-BLOCKED"), KeyB);
        Status(a, HttpStatusCode.Created);
        Status(b, HttpStatusCode.Created);
        using var cancelOwner = new CancellationTokenSource();
        var entered = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstWorker = await StartWorkerAsync(async (request, token) =>
        {
            var call = await ReadWebhookAsync(request, token);
            entered.TrySetResult(call.EventId);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return HttpStatusCode.NoContent;
        });
        var received = new ConcurrentQueue<WebhookCall>();
        var otherWorker = await StartWorkerAsync(async (request, token) =>
        {
            received.Enqueue(await ReadWebhookAsync(request, token));
            return HttpStatusCode.NoContent;
        });

        var outstanding = firstWorker.TryDispatchOneAsync(1, cancelOwner.Token);
        Guid firstEvent;
        try
        {
            firstEvent = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(await otherWorker.TryDispatchOneAsync(1), Is.False);
            Assert.That(await otherWorker.TryDispatchOneAsync(2), Is.True);
            Assert.That(received.Single().RequestId, Is.EqualTo(b.Id));
        }
        finally
        {
            cancelOwner.Cancel();
            try
            {
                await outstanding.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException) when (cancelOwner.IsCancellationRequested)
            {
            }
        }

        var leased = await ReadDbAsync(db => db.OutboxEvents.AsNoTracking().SingleAsync(row => row.EventId == firstEvent));
        Assert.That(leased.State, Is.EqualTo("Sending"));
        Assert.That(leased.LeaseUntilUtc, Is.Not.Null);
        Assert.That(await otherWorker.TryDispatchOneAsync(1), Is.False);
        _clock.Advance(leased.LeaseUntilUtc!.Value - _clock.GetUtcNow().UtcDateTime);
        Assert.That(await otherWorker.TryDispatchOneAsync(1), Is.True);
        Assert.That(received.Where(call => call.RequestId == a.Id).Single().EventId, Is.EqualTo(firstEvent));
        Assert.That(await otherWorker.TryDispatchOneAsync(1), Is.False);
    }

    private async Task<OutboxDispatcher> StartWorkerAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpStatusCode>> send)
    {
        var (_, host) = await StartHostAsync(services =>
            services.AddHttpClient(NotificationServiceCollectionExtensions.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new FakeWebhookHandler(send)));
        return host.Services.GetRequiredService<OutboxDispatcher>();
    }

    private static async Task<WebhookCall> ReadWebhookAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
        Assert.That(request.Content!.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        var payload = await request.Content.ReadAsStringAsync(cancellationToken);
        using var json = JsonDocument.Parse(payload);
        var root = json.RootElement;
        return new WebhookCall(root.GetProperty("eventId").GetGuid(), root.GetProperty("requestId").GetGuid(),
            request.RequestUri!.AbsolutePath, payload);
    }

    private sealed record WebhookCall(Guid EventId, Guid RequestId, string Path, string Payload);

    private sealed class FakeWebhookHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpStatusCode>> call)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(await call(request, cancellationToken));
    }
}
