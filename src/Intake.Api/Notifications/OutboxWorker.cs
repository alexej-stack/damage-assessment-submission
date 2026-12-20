namespace Intake.Api.Notifications;

internal sealed class OutboxWorker(
    OutboxDispatcher dispatcher,
    TimeProvider clock,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    private const int Slots = 8;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = new Dictionary<long, Task>();
        long? lastStarted = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var id in running.Where(p => p.Value.IsCompleted).Select(p => p.Key).ToArray())
                {
                    await running[id];
                    running.Remove(id);
                }

                if (running.Count < Slots)
                {
                    List<long> ready = [];
                    try
                    {
                        ready = await dispatcher.FindReadyCorporationsAsync(stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Could not poll the outbox ({ErrorType}); will retry", ex.GetType().Name);
                    }

                    // Round-robin across due corporations. At most one slot per
                    // corporation on this replica; do not wait for a whole batch.
                    foreach (var id in ready.Where(id => lastStarted is null || id > lastStarted).ToArray()
                                 .Concat(ready.Where(id => id <= lastStarted).ToArray()))
                    {
                        if (running.Count == Slots || stoppingToken.IsCancellationRequested)
                            break;
                        if (running.ContainsKey(id))
                            continue;

                        running.Add(id, RunAttemptAsync(id, stoppingToken));
                        lastStarted = id;
                    }
                }

                await Task.Delay(PollInterval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // In-flight requests observe cancellation, their leases can be recovered.
        }
        finally
        {
            await Task.WhenAll(running.Values);
        }
    }

    private async Task RunAttemptAsync(long corporationId, CancellationToken stoppingToken)
    {
        try
        {
            await dispatcher.TryDispatchOneAsync(corporationId, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Outbox dispatch failed for corporation {CorporationId} ({ErrorType}); a held lease will expire",
                corporationId, ex.GetType().Name);
        }
    }
}
