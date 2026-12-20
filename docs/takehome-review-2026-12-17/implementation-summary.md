# Damage Assessment Intake Service: take-home re-review

**Scope:** All 11 pages of the original Technical Task PDF, including the minimum tests and the submission checklist. Reviewed the local Windows working tree based on `f054a5bed58801c6eb2d084234f75e52210ec0dc`, with the English docs and the six-file domain model split still uncommitted. The run did not use a clean checkout of HEAD alone.

**Verdict at this review:** No missing mandatory business feature was found. The submission package was not yet ready: no accessible repository link or verified current archive with `.git` was found. This is a local take-home assessment, not a production-readiness sign-off.

## Requirements and evidence

| PDF pages | Implemented | Evidence |
| --- | --- | --- |
| 1–2 | .NET 10 API, SQL Server 2022, Compose, versioned schema and demo seed, OpenAPI, health, correlation IDs; no frontend. | `compose.yaml`, `IntakeApp.cs`, EF Core migrations, `HealthEndpointSmokeTests.cs`, `MigrationAndWireContractTests.cs`. |
| 2, 5 | API-key authentication, tenant-scoped reads and writes, per-tenant case-sensitive order uniqueness. Equivalent replays use the original normalized payload and return the current representation; conflicting valid replays return 409. | `IntakeEndpoints.cs`, `SqlAssessmentStore.cs`, `IntakeDbContext.cs`; `AssessmentIntakeTests.cs` covers tenant isolation, replay and concurrent submits. |
| 3–5 | Aggregated field validation, strict incident date boundaries using an injected clock, ordered rules, per-insurer overrides and ordered missing-document reasons. | `RequestValidation.cs`, `AssessmentRules.cs`, `AssessmentRuleTests.cs`, `AssessmentIntakeTests.cs`. |
| 6–7 | Late documents, state transitions, mandatory If-Match, database compare-and-swap, audit in revision order, snapshot watermark and signed keyset cursor for stable insert pagination. | `IntakeEndpoints.cs`, `SqlAssessmentStore.cs`, `AssessmentLifecycleTests.cs`, `AssessmentPaginationTests.cs`. Cursor does not snapshot subsequent changes to mutable fields. |
| 7–9 | Atomic outbox with stable event IDs, lease ownership, retry with increasing delays, terminal failure on the fifth recorded failure, no-URL handling, and per-tenant dispatch slots. Expected business errors use RFC 9457 and preserve check order. | `OutboxDispatcher.cs`, `OutboxWorker.cs`, `OutboxIntegrationTests.cs`, `IntakeEndpoints.cs`. Delivery is at least once; order is not guaranteed. |
| 10–11 | Minimum test scenarios mapped to the source above. README with commands, migrations, guarantees, errors, production limits, AI use and corrected AI mistakes. Postman, diagrams and PDF delivered as supporting material. | [Acceptance matrix](../DamageAssessmentPlan/05-acceptance.md), [README](../../README.md), [Postman collection](../postman/README.md), [results report](../DamageAssessment-Results.html), [architecture atlas](../DamageAssessmentPlan/Architecture-Atlas.pdf). |

## Fresh verification (17 December 2026 UTC / 18 December UTC+3)

Windows x64, .NET SDK 10.0.102, Docker Engine 29.10.2, Compose 5.8.1. SQL image: `mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04`.

| Check | Observed result |
| --- | --- |
| `dotnet test DamageAssessment.slnx --no-restore --verbosity minimal --logger "trx;LogFileName=full.trx" --results-directory artifacts/verification/takehome-review-20261217` | Fresh build and full run: **58/58 passed**, 0 failures, 0 skips; VSTest execution 3 min 8 s. The separate filtered runs confirmed 23 non-SQL and 35 SQL Server tests. |
| Isolated `docker compose ... up --build -d`; then `stop` / `up --no-build -d` | Release image built from the current source, migration job completed. `/ready` returned 200 on the fresh volume and after restart. SQL query after restart returned exactly `20261217000100_InitialSchema` and `20261217000200_DemoSeed`, both recorded with EF Core 10.0.16. |
| `npm exec --offline --yes --package=newman@6.2.3 -- newman run docs/postman/DamageAssessment.postman_collection.json -e docs/postman/DamageAssessment.Local.postman_environment.json --color off` | **21/21 requests and 63/63 assertions passed**, 0 failures, exit 0. Only synthetic requests reached the loopback API. |
| `git diff --check` | Exit 0; Git printed line-ending conversion notices only. |

Local raw evidence (ignored by Git): `artifacts/verification/takehome-review-20261217/full.trx`, `newman.log`, and the Compose image-name override. The verification Compose project's containers, network and database volume were removed. The pre-existing stack was not stopped or modified.

## What remained before finalization

1. **Package the reviewed version.** The current Git commit does not include the English working-tree docs or the six replacement files for the deleted `Models.cs`. Review the diff, stage only intended files, and create an accessible Git link or an archive including `.git`. Exclude unrelated documents, local logs, backup files, and local tool state. Validate the package from a clean checkout before sending. No commit, push or submission was made in this review.
2. **Make the README checklist explicit.** The README already describes choices, limits and levels of testing. Consolidate why the principal alternatives were rejected and why each test level was chosen, then name deliberately untested cases, e.g. process-kill recovery and sustained multi-host operation.
3. **Clarify the error-format edge.** Listed business API errors are covered. Framework-generated unmatched-route 404/405 and the health middleware's 503 do not use the same Problem Details contract. If “all errors” includes these responses, that coverage is incomplete.

## Verification limits

The SQL lease tests simulate interrupted delivery and dispatch from two participants, rather than killing a live worker process. There was no new multi-replica stress run, whole-host failure drill, sustained load test, or production deployment. Production key rotation, separate SQL roles, webhook signing/egress controls, alerting and controlled replay remain outside the local take-home scope.

An independent AI-assisted reviewer completed the source/PDF review; the verification commands were run separately. No application or test code was changed.

## Follow-up after the review

The README now explains the rejected alternatives, the test levels and the deliberate test gaps. Framework-generated 404/405 and readiness 503 now return correlated Problem Details; 405 retains the Allow header and healthy probes keep their existing body. Before the fix, three loopback tests demonstrated the missing format. The final focused run passed all 27 non-SQL cases, including all five readiness and HTTP smoke cases. Production hardening and failure drills remain outside this take-home.
