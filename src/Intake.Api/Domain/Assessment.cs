namespace Intake.Api.Domain;

public sealed record Assessment(
    Guid Id, long CorporationId, long IntakeSeq, long Revision, byte[] Version,
    string ExternalOrderId, string CountryCode, string Currency, decimal EstimatedDamageAmount,
    string DamageType, DateOnly IncidentDate, bool IsEmergency, IReadOnlyList<string> Documents,
    string Status, string Route, string RoutingReason, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

public sealed record AppliedChange(
    string Trigger, string Status, string Route, string RoutingReason, IReadOnlyList<string> Documents);

public sealed record AuditEntry(
    DateTimeOffset OccurredAtUtc, string Trigger, string? StatusBefore, string StatusAfter,
    string? RouteBefore, string RouteAfter);
