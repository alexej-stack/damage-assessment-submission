namespace Intake.Api.Domain;

public sealed record IntakeSubmission(
    string ExternalOrderId, string CountryCode, string Currency, decimal EstimatedDamageAmount,
    string DamageType, DateOnly IncidentDate, bool IsEmergency, IReadOnlyList<string> Documents)
{
    public byte InitialDocumentsMask => AssessmentRules.DocumentMask(Documents);
}

public sealed record RoutingDecision(string Status, string Route, string RoutingReason);
