namespace Intake.Api.Domain;

public interface IAssessmentStore
{
    Task<TenantConfiguration?> AuthenticateAsync(string apiKey, CancellationToken cancellationToken);
    Task<Assessment?> GetAsync(long corporationId, Guid id, CancellationToken cancellationToken);
    Task<IntakeResult> CreateAsync(
        TenantConfiguration tenant, IntakeSubmission submission, RoutingDecision decision, DateTimeOffset now,
        CancellationToken cancellationToken);
    // A null result means the compare-and-swap lost; no audit or outbox mutations were committed.
    Task<Assessment?> UpdateAsync(
        Assessment current, AppliedChange change, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditEntry>> HistoryAsync(long corporationId, Guid id, CancellationToken cancellationToken);
    Task<bool> IsKnownCountryAsync(long corporationId, string countryCode, CancellationToken cancellationToken);
    Task<long> GetWatermarkAsync(long corporationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Assessment>> ListAsync(
        long corporationId, ListFilter filters, long upperIntakeSeq, PageKey? after, int take,
        CancellationToken cancellationToken);
}
