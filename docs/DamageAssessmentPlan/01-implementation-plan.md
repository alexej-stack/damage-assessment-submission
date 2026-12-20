# 01. Architecture and implementation roadmap

## Recommended design

Build one modular service. Pure domain functions calculate routing, determine missing documents, compare normalized submissions, and apply transitions. HTTP does not know SQL, and SQL does not decide statuses. Extra layers, CQRS, microservices, and a broker are unnecessary at this scale. Aim for a complete vertical slice rather than multiple projects. Target **.NET 10 LTS** and the corresponding EF Core major version (the task allows .NET 8+). Pin the verified SDK in `global.json`, container images, and dependencies. If the machine has .NET 8 or 9 already, confirm task compatibility and reproducibility before changing the target.

- **HTTP:** Minimal API, parse `JsonDocument` only after prerequisite checks, consistent Problem Details, and a published OpenAPI contract. Health and OpenAPI are public service endpoints; business endpoints require `X-Api-Key`.
- **Domain:** pure functions, `TimeProvider`, and closed sets for wire strings. Avoid permissive `Enum.TryParse` behavior with numeric or case-insensitive input.
- **SQL:** EF Core for migrations, queries, and transactions; targeted SQL for an atomic outbox claim or a short intake lock where needed. Do not create the schema manually at API startup.
- **Background processing:** `BackgroundService`, row leases, bounded concurrency, and real HTTP delivery. No HTTP inside a request transaction.
- **Verification:** NUnit, `WebApplicationFactory`, and SQL Server Testcontainers; fresh data, a separate tenant/database where needed, a fake receiver, and injected time. Use Compose smoke tests in addition to integration tests.

### Proposed repository layout

    src/Intake.Api/
      Api/               Endpoints, TenantAuth, JsonInput, ApiProblems, CursorCodec
      Domain/            IntakeRules, SubmissionIdentity, Lifecycle, ContractValues
      Persistence/       IntakeDbContext, migrations, command/read queries
      Notifications/     OutboxWorker, claim store, webhook transport
      Program.cs         DI, health, structured logs, migrate command
    tests/Intake.Tests/   unit + real SQL Server integration + fixtures
    ops/                 optional fake receiver and local environment samples
    docs/                this package, with design links from the README
    compose.yaml
    global.json
    README.md

Do not duplicate business rules in SQL beyond data integrity constraints. Do not introduce a generic repository or event sourcing: the append-only audit log is not the source of current state. Dependencies flow from the API to domain functions and persistence, and from the worker to persistence and transport. The domain does not depend on EF or HTTP.

## End-to-end flow

1. An insurer sends a POST. The API resolves `X-Api-Key` to a `CorporationId`; it never takes the tenant from the body.
2. The validator reads all known input fields and the insurer configuration. Invalid requests never reach the replay branch.
3. For an existing request, compare against the original snapshot. For a new key, set the route and initial status, then commit the request, first audit row, and event together.
4. The insurer receives 201/Location/ETag, reads history, or mutates the request using If-Match. The version changes even when adding documents without a status change.
5. The worker polls ready events, sends them, and records the outcome independently of the HTTP endpoint. A worker crash does not undo the commit.

## Time budget: eight hours including verification

| Time | Work and verifiable outcome | Proposed commit |
|---|---|---|
| 0:00–0:40 | Repository, SDK, Compose scaffold, running SQL, test scaffold with fixed time | chore: bootstrap API and SQL |
| 0:40–1:45 | First migration, A/B and DE/AU/US seed, tenant auth, Problem Details, JSON validator, and routing unit tests | feat: schema tenant auth and rules |
| 1:45–3:10 | POST + GET, original snapshot, unique index, transaction for request/audit/outbox, concurrent POST and tenant cases | feat: atomic intake and replay |
| 3:10–4:20 | Documents, transitions, If-Match + SQL CAS, history, error precedence, and a race test | feat: lifecycle and concurrency |
| 4:20–5:00 | GET list, filters, watermark + keyset, timestamp ties and concurrent inserts | feat: stable tenant pagination |
| 5:00–6:20 | Worker, fake receiver, lease, retry and five attempts, isolation from a slow receiver | feat: durable notifications |
| 6:20–7:25 | Consolidate integration tests, test two instances, check OpenAPI/health/logs, run clean Compose | test: verify acceptance paths |
| 7:25–8:00 | README, trade-offs, AI review, archive/repository checks, and interview prep | docs: submission and tradeoffs |

**Cut first:** separate projects, a second database, a UI, a CI platform, a validation framework, a separate OpenAPI/replay UI, receiver-side production deduplication (keep the fake receiver), and extended metrics. If the worker is unfinished at 6:20, document the precise limitation and keep the atomic outbox instead of substituting fire-and-forget delivery. If multiple processes were not tested, state that gap instead of claiming the test proved the guarantee. Stop at 8:00 as the task requires.

## Exit criteria

- Verify that SQL Server actually starts in Docker Desktop before continuing. If the platform cannot run it, the task allows PostgreSQL, but replace migrations, the concurrency token, claim SQL, and integration tests together rather than mixing dialects.
- After implementing POST, prove that a tenant/key produces one creation record and that replay after a mutation returns the current ETag. After lifecycle work, prove a losing CAS leaves no history or outbox row.
- Before handoff, run a clean `docker compose up` and `dotnet test`. Check that migrations and seed are repeatable and OpenAPI lists application responses and headers. The README must make sense without reading this plan.
