using Intake.Api;
using Intake.Api.Host;

if (args.Contains("--migrate-only", StringComparer.Ordinal))
{
    await IntakeApp.MigrateAsync(args.Where(value => value != "--migrate-only").ToArray());
    return;
}

if (args.Contains("--fake-receiver", StringComparer.Ordinal))
{
    await using var receiver = FakeWebhookReceiver.Build(
        args.Where(value => value != "--fake-receiver").ToArray());
    await receiver.RunAsync();
    return;
}

await using var app = IntakeApp.Build(args);
await app.RunAsync();
