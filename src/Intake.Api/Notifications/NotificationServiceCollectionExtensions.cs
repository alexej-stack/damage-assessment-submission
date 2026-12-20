using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Intake.Api.Notifications;

public static class NotificationServiceCollectionExtensions
{
    public const string HttpClientName = "Intake.Webhook";

    public static IServiceCollection AddIntakeNotifications(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<OutboxDispatcher>();
        services.AddHttpClient(HttpClientName, client =>
        {
            // The dispatcher enforces its own deadline using the injected clock.
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        })
        // Default HttpClientFactory logging would include the destination URI.
        .RemoveAllLoggers();

        if (configuration.GetValue("Notifications:Enabled", true))
            services.AddHostedService<OutboxWorker>();

        return services;
    }
}
