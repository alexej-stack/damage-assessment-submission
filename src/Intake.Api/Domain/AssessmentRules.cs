namespace Intake.Api.Domain;

public static class AssessmentRules
{
    public const int MaxDocuments = 20;
    public const string AwaitingDocuments = "AwaitingDocuments";
    public const string Open = "Open";
    public const string InReview = "InReview";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string ExpertReview = "ExpertReview";
    public const string AutomaticReview = "AutomaticReview";
    public const string ManualReview = "ManualReview";
    public const string Created = "Created";
    public const string DocumentsAdded = "DocumentsAdded";
    public const string Start = "Start";
    public const string Complete = "Complete";
    public const string Cancel = "Cancel";

    public static bool IsStatus(string value) =>
        value is AwaitingDocuments or Open or InReview or Completed or Cancelled;

    public static bool IsRoute(string value) => value is ExpertReview or AutomaticReview or ManualReview;

    public static bool IsAction(string value) => value is Start or Complete or Cancel;

    public static bool IsDamageType(string value) => value is "Water" or "Fire" or "Storm" or "Glass" or "Other";

    public static bool IsDocument(string value) => DocumentBit(value) != 0;

    private static byte DocumentBit(string value) => value switch
    {
        "Invoice" => 1,
        "CostEstimate" => 2,
        "DamagePhoto" => 4,
        "Other" => 8,
        _ => 0
    };

    public static byte DocumentMask(IEnumerable<string> documents)
    {
        byte mask = 0;
        foreach (var document in documents)
            mask |= DocumentBit(document);
        return mask;
    }

    private static bool HasPhoto(byte mask) => (mask & 4) != 0;
    private static bool HasEstimateOrInvoice(byte mask) => (mask & 3) != 0;
    private static bool HasRequiredDocuments(byte mask) => HasPhoto(mask) && HasEstimateOrInvoice(mask);

    public static string[] MissingDocuments(string route, IEnumerable<string> documents)
    {
        if (route != ManualReview)
            return [];

        var mask = DocumentMask(documents);
        return (HasPhoto(mask), HasEstimateOrInvoice(mask)) switch
        {
            (false, false) => ["DamagePhoto", "InvoiceOrCostEstimate"],
            (false, true) => ["DamagePhoto"],
            (true, false) => ["InvoiceOrCostEstimate"],
            _ => []
        };
    }

    public static RoutingDecision Route(IntakeSubmission submission, TenantConfiguration tenant)
    {
        if (submission.IsEmergency)
            return new(Open, ExpertReview, "Emergency");

        var country = tenant.Countries[submission.CountryCode];
        if (submission.EstimatedDamageAmount >= country.ExpertThreshold)
            return new(Open, ExpertReview, "ThresholdReached");

        if (tenant.ExpertDamageTypes.Contains(submission.DamageType))
            return new(Open, ExpertReview, "AlwaysExpertDamageType");

        return HasRequiredDocuments(submission.InitialDocumentsMask)
            ? new(Open, AutomaticReview, "RequiredDocumentsPresent")
            : new(AwaitingDocuments, ManualReview, "MissingRequiredDocuments");
    }

    public static AppliedChange? AddDocuments(Assessment assessment, IReadOnlyList<string> incoming)
    {
        if (assessment.Status is not (AwaitingDocuments or Open or InReview))
            return null;

        string[] documents = [..assessment.Documents, ..incoming];
        if (assessment.Status == AwaitingDocuments && HasRequiredDocuments(DocumentMask(documents)))
            return new(DocumentsAdded, Open, AutomaticReview, "LateDocumentsCompleted", documents);

        return new(DocumentsAdded, assessment.Status, assessment.Route, assessment.RoutingReason, documents);
    }

    public static AppliedChange? Transition(Assessment assessment, string action)
    {
        var next = (assessment.Status, action) switch
        {
            (Open, Start) => InReview,
            (InReview, Complete) => Completed,
            (AwaitingDocuments or Open or InReview, Cancel) => Cancelled,
            _ => null
        };

        return next is null ? null : new(action, next, assessment.Route, assessment.RoutingReason, assessment.Documents);
    }
}
