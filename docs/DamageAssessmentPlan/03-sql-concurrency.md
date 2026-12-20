# 03. SQL Server: data, idempotency, and concurrency

## Schema

| Table | Keys and fields | Constraints and notes |
|---|---|---|
| Corporation | CorporationId PK, Name, nullable WebhookUrl, LastIntakeSeq bigint default 0 | LastIntakeSeq assigns insertion order per tenant; it is not a request version |
| ApiKey | KeyDigest binary(32) PK, CorporationId FK, IsEnabled | SHA-256 digest of a high-entropy demo key; production needs a secret lifecycle and HMAC/managed secrets. Bound key input length and do not log it |
| Country | CountryCode PK, Currency, ExpertThreshold decimal(28,2) | Exact/BIN2 codes, uppercase codes and positive threshold |
| CorporationCountry | (CorporationId, CountryCode) PK/FK, IsEnabled, nullable ExpertThresholdOverride | Deactivate rather than delete for historical readability. A request preserves its original currency |
| CorporationExpertDamageType | (CorporationId, DamageType) PK | Editable set drawn from the domain types |
| AssessmentRequest | Id GUID PK, CorporationId FK, IntakeSeq, ExternalOrderId, initial fields, InitialDocumentsMask, DocumentsJson, Status, Route, RoutingReason, CreatedAtUtc, UpdatedAtUtc, Revision, Version | Unique(CorporationId, ExternalOrderId) on NVARCHAR(64) COLLATE Latin1_General_100_BIN2; Unique(CorporationId, IntakeSeq); Unique(CorporationId, Id) for composite FKs. Version is rowversion; Revision is bigint 1..n. Timestamps use datetime2(7) with DateTimeKind.Utc restored explicitly. IncidentDate is SQL date |
| AssessmentAudit | (CorporationId, RequestId, Revision) PK, OccurredAtUtc, Trigger, Before/AfterStatus, Before/AfterRoute | FK (CorporationId, RequestId), no cascade delete or mutation endpoint; before-values are null only for creation |
| Outbox | EventId GUID PK, tenant/request/revision, EventType, timestamps, PayloadJson, nullable TargetUrl, State, FailureCount, NextAttemptAtUtc, LeaseToken, LeaseUntilUtc, DeliveredAtUtc, LastErrorCode | Composite FK to audit by tenant/request/revision; at most one event per revision; due/lease indexes. See chapter 04 |

Immutable request fields: `CorporationId`, `Id`, `IntakeSeq`, `ExternalOrderId`, country/currency, exact amount, damage type, incident date, emergency flag, `InitialDocumentsMask`, and `CreatedAtUtc`. The current JSON list keeps order and repeats. Four document types use bits 1, 2, 4, and 8 for original-submission comparison. Derive `MissingDocuments` from current route and documents instead of keeping a second mutable representation. The `decimal(28,2)` range allows up to 26 integer digits; check it before conversion. Represent statuses and routes as strings with CHECK constraints or validated enum converters. Avoid undocumented magic values in migrations.

List index: `(CorporationId, CreatedAtUtc DESC, IntakeSeq DESC)`. The unique tenant/sequence index supports and enforces the insertion slice. Inspect plans before adding indexes for every filter combination. The application treats history as append-only; in production consider withholding UPDATE/DELETE privileges from the runtime role and using separate migrator privileges.

## POST: validate before replay and create atomically

1. Resolve the key and read valid configuration as one consistent set (one query or a short read snapshot). Parse, validate, and normalize the body. Do not hold a read transaction open across the counter update to avoid a lock upgrade. Apply the configuration snapshot used by validation. On invalid input return 400 before looking for duplicates.
2. Fast path: read by tenant and normalized external ID. Compare original fields and return 200 with current state/version or 409. This path does not write.
3. If no row exists, begin a Read Committed transaction. Atomically update `Corporation.LastIntakeSeq` and use `OUTPUT inserted.LastIntakeSeq`. The exclusive lock on the corporation row lasts until commit and serializes only short creates for that tenant, not other tenants, GETs, or delivery. Recheck tenant + externalOrderId. If a winner appeared, roll back the counter update and return the winner's current row or conflict. This second SELECT does not replace the unique index.
4. Insert the request with `Revision=1`, the `Created` audit row, and outbox row, then commit. Do not call HTTP in the transaction. Return 201 with the database-generated ID/version values.
5. On a violation of the tenant+order unique constraint (SQL Server 2601/2627; confirm the failed operation and the existence of the matching key after rollback), read again in a fresh context. A matching winner gives 200 or 409. No matching row, a different constraint violation, or transport failure is not a replay; log it as a server failure. Do not continue in a failed transaction.

If an HTTP response is lost after commit, a retry with the same `externalOrderId` recovers the result unless changed configuration now makes the input invalid, in which case it returns 400. Guarantees apply to the tenant/key in the shared database, not to different IDs or outside business effects. Build the response DTO and ETag from the same version of the row.

## Mutations: compare-and-swap and a shared transaction

1. Read by tenant and ID; return 404/428/412 before reading the body. Apply validation and transition rules to the current version. An illegal operation returns 409 without side effects.
2. Begin a transaction. Update the root row using `CorporationId`, `Id`, and the original `Version` in the WHERE clause (EF `IsRowVersion` plus a tenant concurrency token, or an explicit tenant predicate in SQL). Save `Revision+1`, `UpdatedAtUtc`, and changes. With EF tracking, the original token must be the client's tag already matched to the read row.
3. After successful `SaveChanges`, add an audit row and an outbox row if status changed. Save them under the same transaction. Commit before responding. If an audit/outbox insert fails, rollback also undoes the root update.
4. A root `DbUpdateConcurrencyException` gives rollback and 412 without reevaluating the command or inserting an audit row for the loser. Retry only after the client reads and deliberately supplies a new ETag.

SQL rowversion is an opaque 8-byte database counter, not a date or per-request sequence. `Revision` is for audit. Any SQL UPDATE of the root can also invalidate the ETag, which is an acceptable conservative check.

## Pagination without OFFSET

1. Filters: exact status/route enum values; an exact country known to the tenant or present in its history (inactive historical countries remain filterable); ISO 8601 UTC `createdFrom`/`createdTo` allowing `Z` or `+00:00`. The interval includes from and excludes to. `from > to` returns 400; equal bounds may return no results. `pageSize` 1–100, default 50. Reject repeated parameters, invalid numbers, and an empty cursor.
2. On the first page, read the tenant's committed `LastIntakeSeq` without NOLOCK and pick rows with `IntakeSeq ≤ watermark`. The counter update and insert commit together. The tenant lock prevents sequence N+1 from committing before sequence N commits or rolls back. Late inserts cannot appear below the watermark even with equal timestamps or clock shifts. `MAX(IDENTITY)` alone is insufficient because identities are allocated before commit.
3. Sort by `CreatedAtUtc DESC, IntakeSeq DESC`. The cursor carries version, tenant, filter digest, upperSeq, lastUtcTicks, and lastSeq, using Base64url and HMAC SHA-256. Limit length, verify the signature in constant time, and bind it to tenant and filters. Replicas share a signing key. `pageSize` does not change filters and may vary between pages. Invalid and foreign cursors return generic 400 errors.
4. For a subsequent page, add `(CreatedAtUtc < lastUtc) OR (CreatedAtUtc = lastUtc AND IntakeSeq < lastSeq)` to the tenant-scoped query. Fetch `pageSize + 1`. Create the cursor from the last *returned* row only when an extra row exists. Empty or final pages have `nextCursor=null`.

The insert slice prevents gaps or duplicates caused by **inserts** during traversal, including timestamp ties. It is not a snapshot of mutable status/route filters; each page reflects the values at query time. Created timestamps never change on update. A plain seek is cheaper but has no strict insert cutoff; OFFSET can shift the window, and a SQL transaction cannot stay open across HTTP pages.

## Concurrent boundary checks

- One SQL Server, two API hosts, 32 identical concurrent POSTs: 201×1, 200×31, and one request, audit row, and event. Two different valid snapshots result in 409 for the losing variant.
- For `Open`, send Start and Cancel with the same ETag. Expect one 200, one 412, one new audit row, and one event. An injected outbox insert failure must leave the root and history unchanged.
- Hold one create at a barrier before commit, start a second POST for the same corporation, and request a first page before/after. The watermark follows commit order; a fresh traversal sees both rows. Tenant B does not wait on A's lock.
- Check case-sensitive IDs (ORD ≠ ord), independent tenant B keys, and initial-mask deduplication while retaining duplicates in the live list and counting them toward the 20-entry cap.
