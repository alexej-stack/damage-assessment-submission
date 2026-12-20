# Implementation and verification summary

**Date:** December 17, 2026. The implementation is in the existing Windows project and passed local SQL/Compose acceptance.

## Implemented

- ASP.NET Core Minimal API: six business routes, tenant keys, RFC 9457, OpenAPI, correlation IDs, liveness/readiness, routing, and lifecycle.
- SQL Server/EF Core: migrations and seed, tenant scope, comparison against the original request snapshot, a unique request key, `rowversion` compare-and-swap, audit/outbox writes in the same transaction, and a sequence-based insert watermark.
- Outbox worker: conditional leases, bounded HTTP calls, increasing backoff, up to five recorded failures, independent tenant slots, and a fake receiver. Delivery ordering is not guaranteed.
- Dockerfile, Compose, and a separate migration job. The original delivery had seven DOT files, seven SVGs, an HTML index, and a PDF atlas, verified by SHA-256 after writing.
- Local Git with no remote. The starter scaffold is in the first commit; implementation and documentation slices are separate. Unrelated documents, backup files, and `.opencode` were not added.

## Observed checks

| Check | Result |
|---|---|
| `dotnet restore DamageAssessment.slnx` using official NuGet.org | Restored packages for both projects. |
| `dotnet build DamageAssessment.slnx --no-restore` | Two projects; no warnings or errors. |
| `dotnet test DamageAssessment.slnx --no-build --filter 'TestCategory!=SqlIntegration'` | 23/23, including loopback `/health` and migration script generation. |
| Standalone HTTP check | `/health` → 200; `/ready` without SQL → 503; OpenAPI → 200 and documents API keys, JSON, and If-Match/428; unauthenticated malformed POST → 401 with correlation ID; fake receiver → 204. Temporary processes were stopped. |
| Docker Desktop on Windows | Virtual Machine Platform enabled; WSL 3.0.5.0 (WSL 2 mode), Docker Desktop 4.103.0, Docker Engine Linux 29.10.2, Compose v5.8.1. |
| NUnit against dedicated SQL Server 16.0.4315.2 | 58/58, no failures or skips, 2 min 29 s. The separate temporary loopback container was stopped afterward. |
| Default NUnit Testcontainers run, without `DOCKER_HOST` or `INTAKE_TEST_SQL` | 58/58, no failures or skips, 2 min 53 s. |
| Cold Compose start with empty volume | Container restore and publish completed, SQL was healthy, the migrator exited successfully, and API `/ready` returned 200. Exactly 2 migrations, 2 corporations, and 0 requests. |
| Two API replicas, HTTP, and webhook | 16 parallel identical requests: 1×201 and 15×200. Another tenant received 404. Start returned 200/InReview. A stale ETag on the other replica returned 412. The receiver observed the status-change event. |
| Warm Compose restart | The migrator exited successfully again. Replaying the original body returned the same ID and `InReview`. There were 2 migrations, 2 corporations, and 1 request. The same named test volume was used. |

## Local evidence

- Dedicated SQL: `artifacts/verification/sql-20261217T065920Z/full.trx` and `progress.log`.
- Default Testcontainers: `artifacts/verification/testcontainers-20261217T070249Z/full.trx` and `progress.log`.
- Cold and warm Compose runs: `artifacts/verification/compose-20261217T065950Z` (`progress.log`, `cold-up.log`, and `warm-up.log`).
- Raw logs and TRX are excluded from Git through `artifacts/`. Local test paths and ports are not production configuration.

## Reviews and handoff

The [final results report](DamageAssessment-Results.html) reports the separate performance measurements and independent defensive code review. [Postman verification](postman/verification.md) passed 21 of 21 requests and 63 of 63 assertions with Newman 6.2.3. Local acceptance does not verify production readiness. No submission or deployment is part of this handoff.
