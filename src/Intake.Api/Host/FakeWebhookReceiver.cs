using System.Text.Json;

namespace Intake.Api.Host;

public static class FakeWebhookReceiver
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole();

        var app = builder.Build();
        app.MapPost("/hooks/{corporation}", async (
            string corporation, HttpRequest request, ILogger<FakeWebhookNotice> logger,
            CancellationToken cancellationToken) =>
        {
            if (corporation is not ("a" or "b"))
            {
                return Results.NotFound();
            }

            FakeWebhookNotice? notice;
            try
            {
                notice = await request.ReadFromJsonAsync<FakeWebhookNotice>(cancellationToken);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                return Results.BadRequest();
            }

            if (notice is null || notice.EventId == Guid.Empty || notice.RequestId == Guid.Empty ||
                string.IsNullOrWhiteSpace(notice.EventType))
            {
                return Results.BadRequest();
            }

            logger.LogInformation("Demo webhook {Corporation} received {EventId} {RequestId} {EventType}",
                corporation, notice.EventId, notice.RequestId, notice.EventType);
            return Results.NoContent();
        });
        return app;
    }

    private sealed record FakeWebhookNotice(Guid EventId, Guid RequestId, string EventType);
}
