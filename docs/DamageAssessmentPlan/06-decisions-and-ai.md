# 06. Decisions, sources, and AI use

## Decisions to document in the README

| Topic | Chosen behavior and limit |
|---|---|
| Required fields and JSON | Aggregate all detectable errors in a readable object. Unreadable JSON uses errors["$"]. Read the body after auth/lookup/preconditions and document it explicitly in OpenAPI. |
| Normalization | Trim the external ID and preserve case. Use decimal without double. Compare documents as a set only for replay. Reject 1.230 and 1e-3. Chapters 02 and 03 describe the range accepted without rounding. |
| Documents | Missing/null documents in intake default to []. Append requires a nonempty array. If 20 entries have been added but the set is still incomplete, no more can be added or removed; Cancel remains available. |
| If-Match | One strong ETag. Weak, invalid, list, and wildcard values return 412 in this application. This is not a general HTTP conditional-request handler. |
| Configuration | Read settings for new requests. Disabling a country affects replay validation. Deactivation preserves history and filtering for that country. |
| Listing | A strict insert cutoff, not a version of all fields. The tenant row serializes short creates only; reassess that choice under high load. |
| Webhook | Target URL and immutable payload snapshot; SQL claim/lease; up to five confirmed failures; no ordering guarantee. Failed rows remain. Manual replay is a future production improvement. |
| Time | Inject clocks for domain and background tests. The three-year limit is calendar-based; leap-day behavior is part of the contract. SQL rowversion is not a timestamp. |
| Scope | No frontend, generic rule engine, broker, or admin UI. List operating improvements separately and be explicit about mandatory features that were not implemented. |

**Open at planning time, not blockers to the plan:** actual receipt date; Windows architecture and availability of .NET SDK/Docker Desktop; contents of the existing docs folder. Use a separate `DamageAssessmentPlan` folder without overwriting existing project files. Check the real path, `.git`, local instructions, and uncommitted changes before editing. Do not commit or send automatically.

### Three interview questions

1. **Why is a SELECT not enough?** Two clients can both see no row. The unique constraint lives in the shared database, and the short tenant transaction also protects the pagination insert watermark. Replay compares the original snapshot but returns the current record.
2. **What if the application stops between SQL and HTTP?** The API commits the outbox with the request. Delivery resumes after recovery. If the receiver accepted a payload and the database lost its acknowledgement, the same EventId can arrive again. The service cannot promise exactly-once effects in another system.
3. **How do you extend the service?** A country needs data in Country and CorporationCountry, then smoke tests for currency and threshold without changing auth/tenant isolation. A routing rule changes the pure rule order and reason, with unit and integration coverage. A new status requires the transition table, CAS and terminal-state checks, history, webhook payload, OpenAPI, and the test matrix.

### Primary technical references

- [ASP.NET Core: Minimal API parameter binding](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/parameter-binding?view=aspnetcore-10.0#binding-failures): why a binding error can return 400 before the required checks.
- [RFC 9457, Problem Details](https://www.rfc-editor.org/rfc/rfc9457.html#section-3), [RFC 9110, If-Match](https://www.rfc-editor.org/rfc/rfc9110.html#section-13.1.1), and [RFC 6585, 428](https://www.rfc-editor.org/rfc/rfc6585.html#section-3).
- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) and [SQL Server container requirements](https://learn.microsoft.com/en-us/sql/linux/install-upgrade/quickstart-install-docker).
- [EF Core optimistic concurrency](https://learn.microsoft.com/en-us/ef/core/saving/concurrency), [transactions](https://learn.microsoft.com/en-us/ef/core/saving/transactions), [collations](https://learn.microsoft.com/en-us/ef/core/miscellaneous/collations-and-case-sensitivity), and [SQL Server unique indexes](https://learn.microsoft.com/en-us/sql/relational-databases/indexes/create-unique-indexes).
- [Keyset pagination](https://learn.microsoft.com/en-us/ef/core/querying/pagination) and [SQL Server IDENTITY guarantees](https://learn.microsoft.com/en-us/sql/t-sql/statements/create-table-transact-sql-identity-property). The tenant watermark is a project design decision.
- [Compose startup order](https://docs.docker.com/compose/how-tos/startup-order/) and [applying EF migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying).
- [HTTP redirect handling](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclienthandler.allowautoredirect), [HTTP retry handlers](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience), and [ExecuteUpdate/affected rows](https://learn.microsoft.com/en-us/ef/core/saving/execute-insert-update-delete#concurrency-control-and-rows-affected).
- [SQL Server Testcontainers](https://dotnet.testcontainers.org/modules/mssql/), [ASP.NET Core integration tests](https://learn.microsoft.com/en-us/aspnet/core/test/integration-tests), and [FakeTimeProvider](https://learn.microsoft.com/en-us/dotnet/core/extensions/timeprovider-testing).

### AI use log

Four AI agents independently read the full task during planning. Worcer consolidated their recommendations into the documents and diagrams. This describes the planning process, not proof that the service works.

Assignments:
1. API: map inputs and outputs, validation and normalization, tenant scope, routing and state matrices, ambiguities, and choices for a 6–8 hour time box.
2. Persistence: design SQL Server/EF Core, migrations and seed, Compose, idempotency, ETag/CAS, transactional boundaries, and verification criteria.
3. Notifications: separate requirements from design choices for outbox durability, claims/retries, audit, and failure modes.
4. QA: trace requirements to pages, make a matrix, design negative and concurrency scenarios, identify the critical path, and prepare an interview checklist.

A real early drafting error shortened a status to `Waiting`. Checking the summary against the task's state table (p. 6) identified the exact name `AwaitingDocuments`. The summary, matrix, and diagram were corrected. This was caught in design review, not by executing the application. Later implementation-stage examples are recorded in the [project README](../../README.md). Do not publish third-party task material or secrets without permission.
