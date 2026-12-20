using System.Globalization;
using System.Text;
using Intake.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Intake.Api.Notifications;

public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory clients,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(5);
    private const int FailureLimit = 5;

    internal async Task<List<long>> FindReadyCorporationsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntakeDbContext>();
        return await Ready(db.OutboxEvents, clock.GetUtcNow().UtcDateTime)
            .Select(e => e.CorporationId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Claims and processes at most one eligible event for this corporation.
    /// Returns false if no event was available or another dispatcher won the claim.
    /// </summary>
    public async Task<bool> TryDispatchOneAsync(long corporationId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntakeDbContext>();

        var eventId = await Ready(db.OutboxEvents, clock.GetUtcNow().UtcDateTime)
            .Where(e => e.CorporationId == corporationId)
            .OrderBy(e => e.NextAttemptAtUtc ?? e.LeaseUntilUtc)
            .ThenBy(e => e.OccurredAtUtc)
            .ThenBy(e => e.EventId)
            .Select(e => (Guid?)e.EventId)
            .FirstOrDefaultAsync(cancellationToken);

        if (eventId is not Guid id)
            return false;

        var token = Guid.NewGuid();
        var now = clock.GetUtcNow().UtcDateTime;
        var leaseUntil = now.Add(LeaseDuration);
        // Selecting a candidate does not grant ownership. A single conditional SQL
        // statement arbitrates across processes and is committed before the POST.
        var claimed = await Ready(db.OutboxEvents, now)
            .Where(e => e.CorporationId == corporationId && e.EventId == id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(e => e.State, "Sending")
                .SetProperty(e => e.NextAttemptAtUtc, (DateTime?)null)
                .SetProperty(e => e.LeaseToken, (Guid?)token)
                .SetProperty(e => e.LeaseUntilUtc, (DateTime?)leaseUntil), cancellationToken);

        if (claimed == 0)
            return false;

        var owned = db.OutboxEvents.Where(e =>
            e.CorporationId == corporationId && e.EventId == id &&
            e.State == "Sending" && e.LeaseToken == token);
        var item = await owned
            .Select(e => new { e.RequestId, e.FailureCount, e.TargetUrl, e.PayloadJson })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null || clock.GetUtcNow().UtcDateTime.Add(HttpTimeout) >= leaseUntil)
            return true; // Lease was lost or there is not enough time left to send.

        var result = await SendAsync(item.TargetUrl, item.PayloadJson, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var completedAt = clock.GetUtcNow().UtcDateTime;
        var failures = item.FailureCount + (result.ErrorCode is null ? 0 : 1);
        var state = result.ErrorCode is null ? "Delivered" : failures == FailureLimit ? "Failed" : "Pending";
        DateTime? nextAttempt = state == "Pending" ? completedAt.AddSeconds(1 << failures) : null;
        DateTime? deliveredAt = state == "Delivered" ? completedAt : null;
        var finalized = await owned.ExecuteUpdateAsync(setters => setters
            .SetProperty(e => e.State, state)
            .SetProperty(e => e.FailureCount, failures)
            .SetProperty(e => e.NextAttemptAtUtc, nextAttempt)
            .SetProperty(e => e.LeaseToken, (Guid?)null)
            .SetProperty(e => e.LeaseUntilUtc, (DateTime?)null)
            .SetProperty(e => e.DeliveredAtUtc, deliveredAt)
            .SetProperty(e => e.LastErrorCode, result.ErrorCode), cancellationToken);

        if (finalized == 0)
        {
            logger.LogDebug("Ignored stale delivery result for event {EventId}, corporation {CorporationId}", id, corporationId);
            return true;
        }

        logger.Log(state == "Failed" ? LogLevel.Warning : LogLevel.Information,
            "Webhook {State}: event {EventId}, request {RequestId}, corporation {CorporationId}, failures {FailureCount}, HTTP {StatusCode}, error {ErrorCode}",
            state, id, item.RequestId, corporationId, failures, result.StatusCode, result.ErrorCode);
        return true;
    }

    private static IQueryable<OutboxEvent> Ready(IQueryable<OutboxEvent> events, DateTime now) =>
        events.Where(e =>
            (e.State == "Pending" && e.NextAttemptAtUtc <= now) ||
            (e.State == "Sending" && e.LeaseUntilUtc <= now));

    private async Task<DeliveryResult> SendAsync(string? targetUrl, string payload, CancellationToken stoppingToken)
    {
        if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var target) ||
            (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) ||
            target.UserInfo.Length != 0)
            return new("invalid_target", null);

        using var timeout = new CancellationTokenSource(HttpTimeout, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken);
        using var client = clients.CreateClient(NotificationServiceCollectionExtensions.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, target)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var code = (int)response.StatusCode;
            return new(response.IsSuccessStatusCode ? null : "http_" + code.ToString(CultureInfo.InvariantCulture), code);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return new("timeout", null);
        }
        catch (HttpRequestException)
        {
            return new("connection_error", null);
        }
    }

    private sealed record DeliveryResult(string? ErrorCode, int? StatusCode);
}
