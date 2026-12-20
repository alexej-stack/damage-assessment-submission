# Damage Assessment Intake Service

REST API for insurers to submit damage assessment requests. Built with ASP.NET Core/.NET 10, EF Core 10, SQL Server 2022 Developer, and NUnit. The API, one-shot migration job, and test webhook receiver use the same container image. There is no frontend or message broker.

**Latest verification:** 70 NUnit tests passed (40 SQL integration and 30 fast cases), with no failures or skips and a clean build. Earlier local acceptance also covered cold and warm Compose starts, two API replicas, and test webhook delivery. See the [review follow-up](docs/project-review/implementation-summary.md) for the latest regression tests and their results.

**Time spent on the assignment:** approximately 5 hours in total.

## Run locally

Requires the .NET 10 SDK ≥10.0.102 (see `global.json`), Docker with Linux/amd64 containers, and Compose V2. On Windows, the Docker Desktop WSL backend requires WSL 2. Compose uses the SQL Server image tag `2022-CU27-GDR2-ubuntu-22.04`. EF Core and OpenAPI are pinned to 10.0.16.

```powershell
docker compose up --build -d
docker compose ps -a
Invoke-RestMethod http://127.0.0.1:8080/health
Invoke-RestMethod http://127.0.0.1:8080/ready
docker compose logs migrate receiver
```

`docker compose up` also builds a missing local image. Service endpoints: `/health` for liveness, `/ready` for SQL and migration readiness, and `/openapi/v1.json` for OpenAPI. SQL and the receiver do not publish host ports. `docker compose down` preserves the volume; `down -v` deletes local data.

Outside Compose, set `ConnectionStrings__IntakeDb`. Give all replicas the same `Pagination__SigningKey` (Base64 for at least 32 random bytes). Without it, cursors work only in the issuing process and do not survive restart. An invalid configured signing key causes startup to fail before the API listens. To disable automatic webhook delivery, set `Notifications__Enabled=false`. For an already running **local** target database, migrate with `dotnet run --project src/Intake.Api -- --migrate-only` and start the API with `dotnet run --project src/Intake.Api -- --urls http://127.0.0.1:5080`. The demo tenant keys, SQL password, and cursor signing key are not for production.

## Tests

```powershell
dotnet restore DamageAssessment.slnx
dotnet build DamageAssessment.slnx --no-restore
dotnet test DamageAssessment.slnx
# Fast tests only, without Docker or SQL Server:
dotnet test DamageAssessment.slnx --no-build --filter 'TestCategory!=SqlIntegration'
```

The full test run starts isolated SQL Server through Testcontainers. Alternatively, set `INTAKE_TEST_SQL` to a **dedicated local** SQL Server instance with permission to create and drop test databases only. Do not point it at a live database. `INTAKE_TEST_SQL_IMAGE` overrides the test image tag. The fast tests cover domain transitions, document-set normalization, HTTP liveness, and generation of an idempotent migration script without a server. Real SQL tests verify uniqueness, atomic writes, compare-and-swap updates, keyset pagination, and outbox durability.

On Windows, use Docker Desktop's Linux engine. Leave `DOCKER_HOST` unset for automatic Testcontainers discovery; if you set it explicitly, use a local `npipe://./pipe/<name>` address. See the verification records below for the original baseline and the latest run.

### Why these test levels

- Fast domain and contract tests exercise routing, normalization and state rules without a SQL process. Loopback HTTP tests are used for routing, headers and response bodies because these can differ from direct method calls.
- Real SQL Server is used for idempotent races, conditional writes, audit/outbox rollback and cursor stability because those properties depend on constraints, isolation and database-generated versions. EF InMemory or SQLite would not exercise the same behavior.
- Compose and the Newman collection check the user-facing startup sequence, actual migrations, and the published HTTP contract separately from the NUnit fixtures.

## API example

Base path B = `/api/assessment-requests`. Demo keys only: insurer A uses `demo-corporation-a-assessment-2026` and B uses `demo-corporation-b-assessment-2026`.

```powershell
$base = 'http://127.0.0.1:8080/api/assessment-requests'
$key = @{ 'X-Api-Key' = 'demo-corporation-a-assessment-2026' }
$submission = @{
  externalOrderId = 'DEMO-' + [guid]::NewGuid().ToString('N')
  countryCode = 'DE'; currency = 'EUR'; estimatedDamageAmount = 4200.50
  damageType = 'Water'; incidentDate = [DateTime]::UtcNow.ToString('yyyy-MM-dd')
  documents = @('CostEstimate','DamagePhoto')
} | ConvertTo-Json -Compress
$created = Invoke-WebRequest -Method POST -Uri $base -Headers $key -ContentType 'application/json' -Body $submission
$item = $created.Content | ConvertFrom-Json
$latest = Invoke-WebRequest -Method POST -Uri $base -Headers $key -ContentType 'application/json' -Body $submission
$start = $key.Clone()
$start['If-Match'] = [string]($latest.Headers.ETag | Select-Object -First 1)
Invoke-RestMethod -Method POST -Uri "$base/$($item.id)/transitions" -Headers $start -ContentType 'application/json' -Body '{"action":"Start"}'
Invoke-RestMethod -Uri "$base/$($item.id)/history" -Headers $key
Invoke-RestMethod -Uri ($base + '?countryCode=DE&pageSize=10') -Headers $key
docker compose logs receiver
```

The first POST returns 201 with Location and ETag. An equivalent replay returns 200 with current fields and the original `id` and `createdAtUtc`. A different valid body with the same trimmed ID returns 409. Invalid input returns 400 before replay is checked. Other operations: `GET B/{id}`, `GET B/{id}/history`, `GET B`, `POST B/{id}/documents`, and `POST B/{id}/transitions`. Mutations require one strong ETag in If-Match: missing returns 428; weak, stale, a list, or `*` returns 412. Each list item includes its ETag. Pagination uses a signed opaque cursor and `pageSize` 1–100 (default 50). An empty document upload returns 400. The combined 20-item limit counts duplicates.

Problem Details (`application/problem+json`): `unauthorized` 401; `not_found` 404; `validation_failed` 400 (field-level `errors`); `external_order_conflict` 409 (`externalOrderId`); `state_conflict` 409 (`currentStatus`, `attemptedTrigger`); `if_match_required` 428; `precondition_failed` 412; `internal_error` 500; `request_body_too_large` 413 when the server rejects an oversized body during reading; `request_rejected` for other server-reported request errors not covered by the preceding codes. Unknown IDs and IDs belonging to another tenant produce the same response. Mutation checks follow 401 → 404 → 428 → 412 → 400 → 409. Logs are structured and responses return `X-Correlation-Id`. Unmatched paths also return `not_found` (404). Wrong methods return `method_not_allowed` (405) and preserve `Allow`. Unready `/ready` returns `not_ready` (503); healthy probes still return plain-text `Healthy`.

Routing reasons in priority order: `Emergency`, `ThresholdReached`, `AlwaysExpertDamageType`, `RequiredDocumentsPresent`, `MissingRequiredDocuments`. `LateDocumentsCompleted` applies only after all missing documents are added. History triggers: `Created`, `DocumentsAdded`, `Start`, `Complete`, `Cancel`. History is ordered by revision, oldest first.

## Design choices and limits

- **Database and migrations.** The task prefers SQL Server. EF Core handles versioned migrations, data access, and transactions. One `migrate` job applies the schema and demo seed after SQL passes its health check. Compose waits for that job to finish successfully before starting the API. Normal replicas never change the schema on startup.
- **Idempotency and concurrent writes.** A database constraint enforces `UNIQUE(tenant, externalOrderId)` on a case-sensitive column, without in-process locking. Replay compares the original scalar values and document set rather than mutable fields. The guarantee is scoped to the shared database and business key. Losing the response after commit does not lose the request. Mutations use a conditional SQL update with `rowversion` in the same transaction as the audit and outbox writes. UTC time is not the version.
- **Listing.** A seek over immutable `CreatedAtUtc` and tenant `IntakeSeq` uses a transactional insert watermark. It does not snapshot mutable fields. Briefly serializing creates inside one tenant preserves a consistent watermark; measure lock contention for high-traffic tenants. Existing requests keep their routes when rules change. Replays always pass current validation first.
- **Delivery.** Each replica runs a worker with up to eight tenant slots and at most one active slot per tenant in that process. SQL claims use a 30-second lease; HTTP times out after five seconds. Only the current `LeaseToken` holder can acknowledge the outcome. HTTP 2xx succeeds; redirects are not followed, and other non-2xx responses, timeouts, and connection errors fail. Four delayed retries follow the initial failure. After the fifth failure the event remains `Failed`. No URL means `NotApplicable`. If the worker crashes before acknowledging delivery, the receiver may see the same event again and should deduplicate by `EventId`. **Per-request delivery order is not guaranteed.** The fake receiver logs IDs only, stores no data, and does not simulate deduplication.
- **Before production.** Separate migrator and runtime roles; add managed secrets and independent rotation for multiple tenant keys, HMAC-signed webhooks, controlled HTTPS egress, delivery latency and `Failed` metrics, a controlled replay process, and load testing. An admin UI, a broker, and production infrastructure are out of scope.
- **Verification boundary.** Cold and warm launches, SQL replay/cursor/outbox behavior, and two API replicas were verified locally on one PC. Whole-host resilience, sustained load, and production configuration were not verified.

### Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| In-process lock or read-before-insert alone | Neither guarantees uniqueness across replicas; the SQL unique constraint arbitrates concurrent inserts. |
| Offset pagination | New inserts can shift offsets and cause gaps or repeats. A seek cursor plus an insert watermark keeps the scan stable across inserts. |
| Allow every API replica to migrate at startup | A one-shot migration job keeps runtime startup predictable and separates schema ownership from request serving. |
| Direct webhook in the request or a separate broker | A direct call cannot commit atomically with the database write. A broker would add infrastructure without removing the need for a durable handoff. A SQL outbox fits the local task. |

### Deliberately not tested

No process-kill recovery drill, sustained multi-host load test, whole-host outage simulation, or production secret rotation and egress validation. The outbox lease tests simulate interrupted delivery and recovery; they do not kill a live process. The local two-replica run is not an SLA or a production failover exercise.

## Postman

[Local Postman collection and environment](docs/postman/README.md): import both JSON files and use Runner to execute 21 requests against your local API. Change the environment's `baseUrl` if you use another port. Do not send demo requests to an external service. [Newman 6.2.3 results](docs/postman/verification.md): 21 of 21 requests, 63 of 63 assertions, exit code 0.

## Plans, diagrams, and AI use

[Final results (HTML)](docs/DamageAssessment-Results.html): verified outcomes, performance measurements, and defensive code review findings.

[Implementation plan](docs/implementation-plan.md) · [Architecture package](docs/DamageAssessmentPlan/index.html) · [Diagram review](docs/diagram-review.md) · [Acceptance matrix](docs/DamageAssessmentPlan/05-acceptance.md) · [Verification summary](docs/implementation-summary.md) · [Clean Code review](docs/clean-code-review.md) · [Final take-home re-review](docs/takehome-review-2026-12-17/implementation-summary.md).

AI assistants helped with research, implementation, and independent review across API/domain, data, notifications, QA, diagrams, and integration. One real AI mistake: the initial keyset diagram used `LIMIT pageSize + 1` despite the choice of SQL Server. A dialect check caught it, and the diagram was corrected to TOP / EF Core Take. In another draft, `.Accepts<T>()` metadata for OpenAPI could make routing return 415 before authorization. An independent OpenAPI transformer now documents the request body without adding that routing metadata. The planning package and project instructions are included; private system instructions are not.

The local SQL/Compose acceptance, isolated performance measurements, and independent defensive review are complete. See the [final results](docs/DamageAssessment-Results.html) for p50/p95, throughput, test parameters, and residual risks.
