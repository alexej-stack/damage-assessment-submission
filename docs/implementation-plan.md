# Working implementation plan: Damage Assessment Intake Service

Updated December 17, 2026. **Status: local SQL/Compose acceptance passed.** Real SQL Server: 58/58 NUnit tests. Cold and warm Compose starts and two API replicas were verified. The [final results report](DamageAssessment-Results.html) records separate performance measurements and an independent defensive review.

Source: all 11 pages of `Technical Task Damage Assessment Intake Service.pdf`. The task allows 6–8 hours; stop at the limit and record omitted work and why. The seven-day window starts on actual receipt, which the date printed on the task does not establish. Submission requires Git history, source, tests, and README, through an accessible link or an archive containing `.git`. Local Git history exists with no remote. Do not publish, send, or commit unrelated files automatically.

Full design package: [architecture and contract](DamageAssessmentPlan/README.md), [diagrams and matrix](DamageAssessmentPlan/index.html), and [diagram review](diagram-review.md). The implementation follows the clarified plan below; check the documentation against the code before submission.

## Implementation decisions

| Decision | Verification |
|---|---|
| ASP.NET Core Minimal API, .NET 10 + EF Core 10, SQL Server 2022 Developer, NUnit | The task prefers SQL Server. An earlier draft used PostgreSQL; this project supports one engine. Unit tests run without a database, and integration tests use real SQL Server. |
| One image for HTTP and BackgroundService, also used by a one-shot migrator and separate fake receiver | Compose: SQL health → migration exit 0 → API. Migration history makes the job repeatable; the API does not change schema on startup. The separate receiver is for local testing, not real destinations or secrets. |
| X-Api-Key resolves to a tenant; reads and writes are scoped; foreign IDs look missing | A/B may submit the same external ID without conflict. Cross-tenant GET, history, and mutations return 404. Errors 400/401/404/409/412/428 use RFC 9457 and a stable code. |
| Create: auth → full validation → idempotency and first matching rule | Validate before lookup. Enforce UNIQUE(tenant, trimmed case-sensitive externalOrderId), and compare the immutable original fields and document set. Create writes request, audit, and outbox atomically. Replay leaves state unchanged and returns the current ETag. |
| Lifecycle through If-Match and SQL rowversion | Auth → tenant-scoped lookup → missing/stale If-Match → body validation → legality of the operation. SQL CAS prevents two updates from one version. A losing 412 writes no audit/event. History is append-only and sorted by Revision. |
| Descending keyset by CreatedAtUtc and tenant IntakeSeq, with a tenant counter watermark | The traversal retains existing inserts and excludes late inserts, even when timestamps tie. HMAC cursor uses a shared key and binds tenant and filters. Dates are [from,to); size 1–100, default 50. The insert boundary does not snapshot mutable route/status. |
| Transactional outbox plus short SQL lease; HTTP outside the transaction | Emit on creation and status changes, not append without a change. Retries keep the event ID. HTTP 2xx succeeds; confirmed failures allow 1+4 attempts. Retain Failed; no URL means NotApplicable. A slow tenant does not block others unless all slots are occupied, and neither ordering nor exactly-once is promised. |

Contract and rules are under `src/Intake.Api/Api` and `Domain`; EF/SQL and versioned migrations are under `Persistence`, the outbox worker under `Notifications`, and tests under `tests/Intake.Tests`. Verify route, reason, history trigger, and error code values against code and README. Update the documentation if approved contract values change. `/health` (process), readiness (connection and migration), and OpenAPI are separate from business endpoints.

## Work sequence

| Time from start | Step and smallest verifiable outcome |
|---:|---|
| 0:00–0:35 | Read AGENTS.md, project skills, SDK/SQL/Docker setup, and existing files. Cross-check the task, contract, and diagrams. Divide Api/Domain, Persistence, Worker, QA, and integration ownership. Do not block on optional diagram tooling. |
| 0:35–2:10 | Vertical slice: migrations and seed (A, B; DE/EUR 10000, AU/AUD 12000, US/USD 15000; B DE 5000; always Fire for A, Fire/Storm for B; one webhook URL each), tenant auth, JSON parsing, create/read. Check 201/200/409, foreign 404, and concurrent POST. |
| 2:10–3:35 | Documents, transitions, ETag, audit, and atomicity. Exercise 401→404→428→412→400→409 and concurrent mutations. |
| 3:35–4:20 | Listing, filters, HMAC cursor/watermark, equal timestamps and concurrent inserts. |
| 4:20–5:40 | Worker + fake receiver, cross-replica leases, retries/outcomes, and isolation. Test 503→204, no URL, and survival after restart. |
| 5:40–6:40 | Integrate contributions, restore, build, run NUnit and cold/warm Compose. Verify OpenAPI, HTTP contracts, correlation IDs, and SQL invariants. |
| 6:40–8:00 | Prioritize failing checks, reconcile diagrams with code, update README/AI documentation and limits. Prepare a reproducible Git artifact once delivery method is agreed; state anything unfinished. |

If time is short, prioritize tenant isolation, validation, idempotency, CAS, and real SQL verification, then the remaining requirements. Before handoff, check clean Compose, `dotnet test DamageAssessment.slnx`, HTTP smoke, concurrency design, and the acceptance matrix. Stop only your own test processes and leave no temporary jobs running on the user's PC.

## Required acceptance matrix

- **Task pp. 1–2:** reproducible Compose, SDK/Docker versions, real SQL, migrations/seed, OpenAPI/health/correlation, two tenants, 401 and foreign 404.
- **Task pp. 3–5:** aggregated JSON/type/null errors, exact enum values, 20 documents, decimal and the three-year calendar range; every routing path, threshold boundaries and overrides, always-expert rules, and three missing-document combinations. Configuration changes without redeploy do not rewrite old routing outcomes.
- **Task p. 5:** trimmed case-sensitive ID; compare amount and initial document set instead of raw JSON; replay after mutation gets current fields/ETag, changed configuration can make replay return 400, and concurrent identical POSTs produce exactly one 201/row.
- **Task pp. 6–7:** state transition matrix, late documents and duplicates counted toward 20, audit per mutation, exactly one success per fixed ETag, pageSize/UTC/cursor validation, and no insert-related gaps or duplicates.
- **Task pp. 7–9:** event and state share one SQL transaction; use the tenant's URL, support no URL, retries for non-2xx/timeouts, restart recovery, five failures, independent workers/tenants, and correct error details and headers.
- **Task pp. 10–11:** one command for objective tests and task coverage, README with trade-offs and simplifications, actual AI use and a real corrected mistake, and a working Git artifact.

## Verified environment and operational notes

- Windows x64, SDK 10.0.102. The starter `DamageAssessment.slnx` initially had no DB, OpenAPI, or business routes. Baseline restore succeeded, build had 0 warnings and 0 errors, and one smoke test passed.
- On Windows, Virtual Machine Platform and WSL 2 were enabled. The verified stack included Docker Engine Linux 29.10.2, Compose v5.8.1, and SQL Server 16.0.4315.2. See the [verification summary](implementation-summary.md) for local evidence and results.
- Existing project skills: `requirements-implementation-plan`, `dotnet-webapi`, `test-authoring`, `optimizing-ef-core-queries`, and `grill-me` → `grilling`. No additional skill was required. Use Grill Me with a recommendation for real architecture choices; verify known facts with tools.

## Independent review after real SQL acceptance

- One AI agent measured reproducible performance against isolated test data (p50/p95, throughput, environment and load parameters). Another independently reviewed tenant/auth, cursors, webhooks, secrets, and secure configuration.
- The [final results report](DamageAssessment-Results.html) records scope, actual SQL/Compose results, measurements, findings, and residual risks. The architecture diagrams and README serve different purposes and do not replace it.
