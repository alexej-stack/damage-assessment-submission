namespace Intake.Api.Domain;

public sealed record TenantConfiguration(
    long CorporationId, string? WebhookUrl, IReadOnlyDictionary<string, CountryPolicy> Countries,
    IReadOnlySet<string> ExpertDamageTypes);

public sealed record CountryPolicy(string Currency, decimal ExpertThreshold);
