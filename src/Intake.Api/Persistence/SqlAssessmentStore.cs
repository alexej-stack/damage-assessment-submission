using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Intake.Api.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Intake.Api.Persistence;

public sealed class SqlAssessmentStore(IntakeDbContext db, IServiceScopeFactory scopes) : IAssessmentStore
{
    private static readonly JsonSerializerOptions EventJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<TenantConfiguration?> AuthenticateAsync(string apiKey, CancellationToken cancellationToken)
    {
        if (apiKey.Length is 0 or > 256)
            return null;

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        var configuration = await db.ApiKeys.AsNoTracking().AsSingleQuery()
            .Where(x => x.IsEnabled && x.KeyDigest.SequenceEqual(digest))
            .Select(x => new
            {
                x.CorporationId,
                x.Corporation.WebhookUrl,
                Countries = x.Corporation.Countries.Where(c => c.IsEnabled).Select(c => new
                {
                    c.CountryCode,
                    c.Country.Currency,
                    Threshold = c.ExpertThresholdOverride ?? c.Country.ExpertThreshold
                }).ToList(),
                DamageTypes = x.Corporation.ExpertDamageTypes.Select(t => t.DamageType).ToList()
            })
            .SingleOrDefaultAsync(cancellationToken);

        return configuration is null ? null : new(
            configuration.CorporationId,
            configuration.WebhookUrl,
            configuration.Countries.ToDictionary(c => c.CountryCode,
                c => new CountryPolicy(c.Currency, c.Threshold), StringComparer.Ordinal),
            configuration.DamageTypes.ToHashSet(StringComparer.Ordinal));
    }

    public async Task<Assessment?> GetAsync(long corporationId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.AssessmentRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CorporationId == corporationId && x.Id == id, cancellationToken);
        return row is null ? null : ToAssessment(row);
    }

    public async Task<IntakeResult> CreateAsync(
        TenantConfiguration tenant, IntakeSubmission submission, RoutingDecision decision, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var externalOrderId = submission.ExternalOrderId.Trim();
        var existing = await FindByOrderAsync(db, tenant.CorporationId, externalOrderId, cancellationToken);
        if (existing is not null)
            return ExistingResult(existing, submission);

        var savingRoot = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            // The corporation row lock is held until commit or rollback. The sequence is
            // never published ahead of the request, even with separate API replicas.
            var intakeSeq = await AllocateIntakeSeqAsync(tenant.CorporationId, tx, cancellationToken);

            existing = await FindByOrderAsync(db, tenant.CorporationId, externalOrderId, cancellationToken);
            if (existing is not null)
            {
                await tx.RollbackAsync(cancellationToken);
                return ExistingResult(existing, submission);
            }

            var row = new AssessmentRequest
            {
                Id = Guid.NewGuid(),
                CorporationId = tenant.CorporationId,
                IntakeSeq = intakeSeq,
                Revision = 1,
                ExternalOrderId = externalOrderId,
                CountryCode = submission.CountryCode,
                Currency = submission.Currency,
                EstimatedDamageAmount = submission.EstimatedDamageAmount,
                DamageType = submission.DamageType,
                IncidentDate = submission.IncidentDate,
                IsEmergency = submission.IsEmergency,
                InitialDocumentsMask = submission.InitialDocumentsMask,
                DocumentsJson = JsonSerializer.Serialize(submission.Documents),
                Status = decision.Status,
                Route = decision.Route,
                RoutingReason = decision.RoutingReason,
                CreatedAtUtc = now.UtcDateTime,
                UpdatedAtUtc = now.UtcDateTime
            };

            db.AssessmentRequests.Add(row);
            savingRoot = true;
            await db.SaveChangesAsync(cancellationToken);
            savingRoot = false;
            AddAuditAndOutbox(row, AssessmentRules.Created, null, null, tenant.WebhookUrl);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);

            return new(IntakeOutcome.Created, ToAssessment(row));
        }
        catch (DbUpdateException ex) when (savingRoot && IsBusinessKeyConflict(ex))
        {
            // The failed transaction is disposed before re-reading. Do not continue
            // saving with the failed Added entry, or classify unrelated errors as repeats.
            db.ChangeTracker.Clear();
            await using var scope = scopes.CreateAsyncScope();
            var fresh = scope.ServiceProvider.GetRequiredService<IntakeDbContext>();
            var winner = await FindByOrderAsync(fresh, tenant.CorporationId, externalOrderId, cancellationToken);
            if (winner is null)
                throw;

            return ExistingResult(winner, submission);
        }
    }

    public async Task<Assessment?> UpdateAsync(
        Assessment current, AppliedChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var target = change.Status == current.Status ? null : await db.Corporations.AsNoTracking()
            .Where(x => x.CorporationId == current.CorporationId)
            .Select(x => x.WebhookUrl)
            .SingleAsync(cancellationToken);

        // Attach the authorized immutable snapshot so the UPDATE uses its version,
        // not a newly loaded version. Only fields assigned after Attach are changed.
        var row = new AssessmentRequest
        {
            Id = current.Id,
            CorporationId = current.CorporationId,
            IntakeSeq = current.IntakeSeq,
            Revision = current.Revision,
            Version = current.Version.ToArray(),
            ExternalOrderId = current.ExternalOrderId,
            CountryCode = current.CountryCode,
            Currency = current.Currency,
            EstimatedDamageAmount = current.EstimatedDamageAmount,
            DamageType = current.DamageType,
            IncidentDate = current.IncidentDate,
            IsEmergency = current.IsEmergency,
            DocumentsJson = JsonSerializer.Serialize(current.Documents),
            Status = current.Status,
            Route = current.Route,
            RoutingReason = current.RoutingReason,
            CreatedAtUtc = current.CreatedAtUtc.UtcDateTime,
            UpdatedAtUtc = current.UpdatedAtUtc.UtcDateTime
        };

        // API request reads are no-tracking. Detach an entity previously returned by
        // a successful write if a non-HTTP caller reuses the same store scope.
        var tracked = db.AssessmentRequests.Local.FirstOrDefault(x => x.CorporationId == row.CorporationId && x.Id == row.Id);
        if (tracked is not null)
            db.Entry(tracked).State = EntityState.Detached;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        db.Attach(row);
        row.DocumentsJson = JsonSerializer.Serialize(change.Documents);
        row.Status = change.Status;
        row.Route = change.Route;
        row.RoutingReason = change.RoutingReason;
        row.UpdatedAtUtc = now.UtcDateTime;
        row.Revision = checked(current.Revision + 1);
        try
        {
            // Compare-and-swap on (Id, CorporationId, OriginalVersion); even a
            // same-status change writes Revision so SQL generates a fresh rowversion.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await tx.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return null;
        }

        AddAuditAndOutbox(row, change.Trigger, current.Status, current.Route, target);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToAssessment(row);
    }

    public async Task<IReadOnlyList<AuditEntry>> HistoryAsync(
        long corporationId, Guid id, CancellationToken cancellationToken)
    {
        var rows = await db.AssessmentAudits.AsNoTracking()
            .Where(x => x.CorporationId == corporationId && x.RequestId == id)
            .OrderBy(x => x.Revision)
            .ToListAsync(cancellationToken);

        return rows.Select(x => new AuditEntry(Utc(x.OccurredAtUtc), x.Trigger,
            x.StatusBefore, x.StatusAfter, x.RouteBefore, x.RouteAfter)).ToArray();
    }

    public async Task<bool> IsKnownCountryAsync(long corporationId, string countryCode, CancellationToken cancellationToken) =>
        await db.CorporationCountries.AsNoTracking().AnyAsync(
            x => x.CorporationId == corporationId && x.CountryCode == countryCode, cancellationToken)
        || await db.AssessmentRequests.AsNoTracking().AnyAsync(
            x => x.CorporationId == corporationId && x.CountryCode == countryCode, cancellationToken);

    public Task<long> GetWatermarkAsync(long corporationId, CancellationToken cancellationToken) =>
        db.Corporations.AsNoTracking().Where(x => x.CorporationId == corporationId)
            .Select(x => x.LastIntakeSeq).SingleAsync(cancellationToken);

    public async Task<IReadOnlyList<Assessment>> ListAsync(
        long corporationId, ListFilter filters, long upperIntakeSeq, PageKey? after, int take,
        CancellationToken cancellationToken)
    {
        var query = db.AssessmentRequests.AsNoTracking()
            .Where(x => x.CorporationId == corporationId && x.IntakeSeq <= upperIntakeSeq);

        if (filters.Status is { } status)
            query = query.Where(x => x.Status == status);
        if (filters.Route is { } route)
            query = query.Where(x => x.Route == route);
        if (filters.CountryCode is { } country)
            query = query.Where(x => x.CountryCode == country);
        if (filters.CreatedFrom is { } from)
        {
            var value = from.UtcDateTime;
            query = query.Where(x => x.CreatedAtUtc >= value);
        }
        if (filters.CreatedTo is { } to)
        {
            var value = to.UtcDateTime;
            query = query.Where(x => x.CreatedAtUtc < value);
        }
        if (after is not null)
        {
            var lastUtc = after.CreatedAtUtc.UtcDateTime;
            var lastSeq = after.IntakeSeq;
            query = query.Where(x => x.CreatedAtUtc < lastUtc
                || (x.CreatedAtUtc == lastUtc && x.IntakeSeq < lastSeq));
        }

        var rows = await query.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.IntakeSeq)
            .Take(take).ToListAsync(cancellationToken);

        return rows.Select(ToAssessment).ToArray();
    }

    private async Task<long> AllocateIntakeSeqAsync(
        long corporationId, IDbContextTransaction tx, CancellationToken cancellationToken)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = tx.GetDbTransaction();
        command.CommandText = """
            UPDATE [dbo].[Corporations] SET [LastIntakeSeq] = [LastIntakeSeq] + 1
            OUTPUT INSERTED.[LastIntakeSeq]
            WHERE [CorporationId] = @tenant;
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@tenant";
        parameter.DbType = DbType.Int64;
        parameter.Value = corporationId;
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync(cancellationToken) is long sequence
            ? sequence
            : throw new InvalidOperationException("The corporation disappeared before intake.");
    }

    private void AddAuditAndOutbox(AssessmentRequest row, string trigger, string? beforeStatus, string? beforeRoute, string? url)
    {
        db.AssessmentAudits.Add(new AssessmentAudit
        {
            CorporationId = row.CorporationId,
            RequestId = row.Id,
            Revision = row.Revision,
            OccurredAtUtc = row.UpdatedAtUtc,
            Trigger = trigger,
            StatusBefore = beforeStatus,
            StatusAfter = row.Status,
            RouteBefore = beforeRoute,
            RouteAfter = row.Route
        });

        if (beforeStatus == row.Status)
            return;

        url = string.IsNullOrWhiteSpace(url) ? null : url;
        var eventId = Guid.NewGuid();
        var requestId = row.Id;
        var eventType = beforeStatus is null ? "AssessmentRequestCreated" : "AssessmentRequestStatusChanged";
        var occurredAtUtc = row.UpdatedAtUtc;

        db.OutboxEvents.Add(new OutboxEvent
        {
            EventId = eventId,
            CorporationId = row.CorporationId,
            RequestId = requestId,
            Revision = row.Revision,
            EventType = eventType,
            OccurredAtUtc = occurredAtUtc,
            PayloadJson = JsonSerializer.Serialize(new
            {
                eventId, requestId, eventType, occurredAtUtc, oldStatus = beforeStatus, newStatus = row.Status
            }, EventJsonOptions),
            TargetUrl = url,
            State = url is null ? "NotApplicable" : "Pending",
            NextAttemptAtUtc = url is null ? null : occurredAtUtc
        });
    }

    private static Task<AssessmentRequest?> FindByOrderAsync(
        IntakeDbContext store, long corporationId, string orderId, CancellationToken cancellationToken) =>
        store.AssessmentRequests.AsNoTracking().SingleOrDefaultAsync(
            x => x.CorporationId == corporationId && x.ExternalOrderId == orderId, cancellationToken);

    private static IntakeResult ExistingResult(AssessmentRequest request, IntakeSubmission submission)
    {
        var equivalent =
            request.ExternalOrderId == submission.ExternalOrderId.Trim()
            && request.CountryCode == submission.CountryCode
            && request.Currency == submission.Currency
            && request.EstimatedDamageAmount == submission.EstimatedDamageAmount
            && request.DamageType == submission.DamageType
            && request.IncidentDate == submission.IncidentDate
            && request.IsEmergency == submission.IsEmergency
            && request.InitialDocumentsMask == submission.InitialDocumentsMask;

        return new(equivalent ? IntakeOutcome.Equivalent : IntakeOutcome.Conflict, ToAssessment(request));
    }

    private static Assessment ToAssessment(AssessmentRequest row) => new(
        row.Id, row.CorporationId, row.IntakeSeq, row.Revision, row.Version.ToArray(),
        row.ExternalOrderId, row.CountryCode, row.Currency, row.EstimatedDamageAmount,
        row.DamageType, row.IncidentDate, row.IsEmergency,
        JsonSerializer.Deserialize<string[]>(row.DocumentsJson)
            ?? throw new InvalidOperationException("Invalid stored documents."),
        row.Status, row.Route, row.RoutingReason, Utc(row.CreatedAtUtc), Utc(row.UpdatedAtUtc));

    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));

    private static bool IsBusinessKeyConflict(DbUpdateException ex) =>
        ex.InnerException is SqlException sql && sql.Errors.Cast<SqlError>().Any(error =>
            error.Number is 2601 or 2627
            && error.Message.Contains(IntakeDbContext.OrderKeyIndexName, StringComparison.Ordinal));
}
