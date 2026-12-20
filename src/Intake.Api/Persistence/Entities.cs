namespace Intake.Api.Persistence;

public sealed class Corporation
{
    public long CorporationId { get; set; }
    public string Name { get; set; } = null!;
    public string? WebhookUrl { get; set; }
    public long LastIntakeSeq { get; set; }
    public ICollection<CorporationCountry> Countries { get; } = new List<CorporationCountry>();
    public ICollection<CorporationExpertDamageType> ExpertDamageTypes { get; } = new List<CorporationExpertDamageType>();
}

public sealed class ApiKey
{
    public byte[] KeyDigest { get; set; } = null!;
    public long CorporationId { get; set; }
    public bool IsEnabled { get; set; }
    public Corporation Corporation { get; set; } = null!;
}

public sealed class Country
{
    public string CountryCode { get; set; } = null!;
    public string Currency { get; set; } = null!;
    public decimal ExpertThreshold { get; set; }
}

public sealed class CorporationCountry
{
    public long CorporationId { get; set; }
    public string CountryCode { get; set; } = null!;
    public bool IsEnabled { get; set; }
    public decimal? ExpertThresholdOverride { get; set; }
    public Country Country { get; set; } = null!;
}

public sealed class CorporationExpertDamageType
{
    public long CorporationId { get; set; }
    public string DamageType { get; set; } = null!;
}

public sealed class AssessmentRequest
{
    public Guid Id { get; set; }
    public long CorporationId { get; set; }
    public long IntakeSeq { get; set; }
    public long Revision { get; set; }
    public byte[] Version { get; set; } = null!;
    public string ExternalOrderId { get; set; } = null!;
    public string CountryCode { get; set; } = null!;
    public string Currency { get; set; } = null!;
    public decimal EstimatedDamageAmount { get; set; }
    public string DamageType { get; set; } = null!;
    public DateOnly IncidentDate { get; set; }
    public bool IsEmergency { get; set; }
    public byte InitialDocumentsMask { get; set; }
    public string DocumentsJson { get; set; } = null!;
    public string Status { get; set; } = null!;
    public string Route { get; set; } = null!;
    public string RoutingReason { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class AssessmentAudit
{
    public long CorporationId { get; set; }
    public Guid RequestId { get; set; }
    public long Revision { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string Trigger { get; set; } = null!;
    public string? StatusBefore { get; set; }
    public string StatusAfter { get; set; } = null!;
    public string? RouteBefore { get; set; }
    public string RouteAfter { get; set; } = null!;
}

public sealed class OutboxEvent
{
    public Guid EventId { get; set; }
    public long CorporationId { get; set; }
    public Guid RequestId { get; set; }
    public long Revision { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string EventType { get; set; } = null!;
    public string PayloadJson { get; set; } = null!;
    public string? TargetUrl { get; set; }
    public string State { get; set; } = null!;
    public int FailureCount { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }
    public string? LastErrorCode { get; set; }
}
