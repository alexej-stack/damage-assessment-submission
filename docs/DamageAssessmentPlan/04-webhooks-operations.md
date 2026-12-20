# 04. Transactional outbox and operations

Technical task, pages 1–2, 7–8, and 10–11. Delivery state lives in the database, not process memory. Receiver behavior cannot change an API result that has already committed.

| Operation | Audit rows | Event |
|---|---:|---|
| Create | 1 | AssessmentRequestCreated |
| DocumentsAdded without a status change | 1 | None |
| Late documents complete the required set | 1 | AssessmentRequestStatusChanged |
| Start, Complete, Cancel | 1 | AssessmentRequestStatusChanged |
| Intake replay, rejected operation, or losing race | 0 | None |

Example payload: `{"eventId":"c07bdca7-1101-4321-847e-2073223e8475","requestId":"65bc9aad-2575-4ee5-a711-029567aa0711","eventType":"AssessmentRequestStatusChanged","occurredAtUtc":"2026-12-01T12:01:00Z","oldStatus":"AwaitingDocuments","newStatus":"Open"}`. Creation events have `oldStatus=null`. The server generates an `EventId` once. It stores the payload and target URL as a snapshot in the business transaction rather than rebuilding them from current state on each retry. Without a URL, keep `NotApplicable`. Adding a URL later does not revive old events. Production needs a policy for queued events when a destination is revoked.

## Algorithm

1. Poll (for example, every 250–500 ms in development). Find tenants with due `Pending` events or expired `Sending` leases. Choose fairly across tenants instead of putting many events from one tenant in a shared FIFO. Allow one active send per tenant per process and up to eight per replica. Do not wait for an entire group before polling again. A slow receiver cannot stop others unless all eight slots are occupied by slow destinations.
2. A conditional UPDATE by tenant and `EventId` rechecks state, due time, and expiry, then sets `Sending`, `LeaseToken`, and `LeaseUntilUtc`. Only the worker that affects one row sends. Commit the claim in its own short transaction. Use database time for scheduling or a shared UTC `TimeProvider` with explicit clock synchronization assumptions. Use a 30-second lease and a 5-second HTTP timeout. An old token cannot acknowledge a new lease.
3. Send one JSON HTTP POST per attempt. Disable redirects, cookies, automatic retries, and hedging. Never forward the incoming API key. Shutdown cancellation is not a failed attempt; leave the lease for recovery. Read response headers only unless the body is needed. Each send uses its own DI scope and DbContext.
4. Finalize only with `WHERE State='Sending' AND LeaseToken=<current token>`. Zero affected rows means the result is stale; leave the row alone. HTTP 2xx sets `Delivered` and `DeliveredAtUtc`. Any 3xx/4xx/5xx, timeout, or connection error increments `FailureCount`. After failures 1–4, return to `Pending` and set `NextAttemptAtUtc` to now + 2/4/8/16 seconds. The fifth failure remains `Failed`, with no sixth attempt. Clear the lease and store a safe `LastErrorCode`.
5. If the process stops after the business commit, the row survives. If it stops after claiming, the lease expires. If the receiver accepted the event before a crash but the SQL acknowledgement was lost, another POST with the same `eventId` is allowed. Ambiguous outcomes can result in more network calls than the confirmed failure count. Receivers should deduplicate by `EventId`, ideally in the same transaction as the business effect. There is no per-request ordering guarantee; a later event may pass an earlier retry.

Candidate indexes: due `(State, NextAttemptAtUtc, CorporationId)` and lease `(State, LeaseUntilUtc, CorporationId)`; confirm them against the real queries. Claim with a conditional UPDATE from discovered candidates; no distributed mutex or broker is needed. Never hold a SQL transaction open during HTTP. At-least-once delivery means a durable, repeatable attempt after commit, not guaranteed success when a receiver stays offline.

## Compose and migrations

- Use a pinned, verified x64 SQL Server 2022 Developer image, `ACCEPT_EULA`, a demo-only password in local Compose, a volume, and a `SELECT 1` health check. Verify the actual `sqlcmd` path and development TLS flag. Avoid publishing the SQL port.
- The `migrate` service uses the same API image after `service_healthy`: `--migrate-only` → EF `MigrateAsync` → exit 0. Version `001_InitialSchema` and `002_DemoSeed`. Seed fixed A/B IDs and demo keys, URLs `http://receiver:8080/hooks/a|b`, three countries, and override values. Restarts do not overwrite configuration edits. EF history and the migration lock provide another safeguard. Scale the API, not the migration job. Normal API startup does not run `EnsureCreated` or `Migrate`.
- Start `api` after `migrate: service_completed_successfully`. All replicas share the database, cursor signing key, and configuration. Separate readiness (SQL + schema) from process liveness, or explicitly document a readiness-only `/health`. For local scaling use distinct override ports or ephemeral host ports; the same fixed host port cannot serve every replica with `--scale`.
- The test receiver logs `eventId` and returns 204. A controllable 503→204 sequence is best exercised in tests. API startup does not depend on receiver availability. Verify cold Compose and a restart with the same volume. Do not run `docker compose down -v` against the user's data.

## Diagnostics, security, and recovery

Log correlation, tenant, request and event IDs, duration, HTTP status, attempt, and worker instance. Omit API keys, secrets, token-bearing URLs, and arbitrary bodies. Monitor `Failed` count, oldest due age, retries, lease expirations, and SQL health. The demo URL comes from database configuration, not intake. Production needs HTTPS, approved destinations and restricted egress to reduce SSRF risk, event signing, key rotation, retention and controlled replay of `Failed` with the original `EventId`, a separate migrator principal, protected secrets, and configuration-change auditing. A production console and full monitoring stack are out of scope.
