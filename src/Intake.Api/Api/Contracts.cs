using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Intake.Api.Domain;

namespace Intake.Api.Api;

// Documentation-only body models. Parse actual HTTP JSON after auth and preconditions.
internal sealed record IntakeBody(
    [property: Required] string ExternalOrderId,
    [property: Required] string CountryCode,
    [property: Required] string Currency,
    [property: Required] decimal EstimatedDamageAmount,
    [property: Required] string DamageType,
    [property: Required] DateOnly IncidentDate,
    bool? IsEmergency,
    [property: MaxLength(20)] string[]? Documents);

internal sealed record DocumentsBody([property: Required, MinLength(1), MaxLength(20)] string[] Documents);
internal sealed record TransitionBody([property: Required] string Action);

internal sealed record AssessmentView(
    Guid Id, string ExternalOrderId, string CountryCode, string Currency, decimal EstimatedDamageAmount,
    string DamageType, DateOnly IncidentDate, bool IsEmergency, string Status, string Route, string RoutingReason,
    IReadOnlyList<string> Documents, string[] MissingDocuments, DateTime CreatedAtUtc, DateTime UpdatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Etag)
{
    internal static AssessmentView From(Assessment item, string? etag = null) =>
        new(item.Id, item.ExternalOrderId, item.CountryCode, item.Currency, item.EstimatedDamageAmount,
            item.DamageType, item.IncidentDate, item.IsEmergency, item.Status, item.Route, item.RoutingReason,
            item.Documents, AssessmentRules.MissingDocuments(item.Route, item.Documents),
            item.CreatedAtUtc.UtcDateTime, item.UpdatedAtUtc.UtcDateTime, etag);
}

internal sealed record AssessmentPage(AssessmentView[] Items, string? NextCursor);

internal sealed record AuditView(
    DateTime OccurredAtUtc, string Trigger, string? StatusBefore, string StatusAfter, string? RouteBefore,
    string RouteAfter)
{
    internal static AuditView From(AuditEntry item) =>
        new(item.OccurredAtUtc.UtcDateTime, item.Trigger, item.StatusBefore, item.StatusAfter,
            item.RouteBefore, item.RouteAfter);
}
