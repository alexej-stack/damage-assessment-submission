# Independent project review

## Scope and verdict

Reviewed commit `8eade15` against the eleven-page technical task, the project plan, and the README. Inspected API/domain logic, SQL persistence, outbox, Compose, and tests. The core take-home workflow works and the architecture is appropriate for the task. The initial review recommended fixing HTTP error handling before submission. This is not a production-readiness sign-off. The review itself was read-only; subsequent changes are recorded below.

## Original findings (before fixes)

1. **API error contract (medium, static review).** [RequestValidation.cs](../../src/Intake.Api/Api/RequestValidation.cs#L33-L49) does not cover property-name decoding failures that can occur during [field lookup](../../src/Intake.Api/Api/RequestValidation.cs#L175-L204). The [generic exception handler](../../src/Intake.Api/Api/IntakeEndpoints.cs#L312-L320) can then return 500 instead of the validation 400 required by the task (pp. 3, 9). The same handler does not preserve known client status codes from body reads, such as a server-enforced 413. Normalize both cases at the appropriate boundary and add HTTP regression tests.
2. **Readiness misses cursor configuration errors (medium, static review).** [CursorCodec.cs](../../src/Intake.Api/Api/CursorCodec.cs#L17-L38) validates its signing key when resolved, whereas [SqlReadiness.cs](../../src/Intake.Api/Host/SqlReadiness.cs#L15-L24) checks the database, not that configuration. An invalid configured signing key can allow readiness to succeed while listing fails. Validate configured keys at startup and keep the documented local fallback for an absent key.
3. **Concurrency tests do not independently prove every SQL safeguard (test gap).** The [HTTP race barrier](../../tests/Intake.Tests/SqlServerIntegrationTests.cs#L331-L341) does not force both requests through the precondition read before the write; the loser can receive 412 without exercising SQL compare-and-swap. The [pagination test](../../tests/Intake.Tests/AssessmentPaginationTests.cs#L44-L60) always inserts equal or newer timestamps, so the seek predicate alone can pass it without the insert watermark. Add deterministic SQL-backed tests for stale writes and for an insert that sorts behind the cursor. An independent database uniqueness check and a create-side rollback test would further strengthen coverage.
4. **Known operational limits.** [OutboxWorker.cs](../../src/Intake.Api/Notifications/OutboxWorker.cs#L25-L49) separates tenants within eight slots per process; when all slots are occupied, other tenants wait. The [design](../DamageAssessmentPlan/04-webhooks-operations.md#algorithm) already acknowledges this; the test uses two dispatchers rather than saturating the scheduler. Do not promise unlimited isolation. A separate static concern is that the [tenant policy query](../../src/Intake.Api/Persistence/SqlAssessmentStore.cs#L22-L36) is not guaranteed to use a point-in-time snapshot under locking READ COMMITTED; test overlapping policy changes if atomic policy revisions become a requirement. Neither multi-host stress nor a live process-kill recovery drill was performed during this review.

## Verified in this review

| Check | Observed result |
|---|---|
| `dotnet build DamageAssessment.slnx` | Success; 0 warnings, 0 errors. |
| `dotnet test DamageAssessment.slnx --no-build --filter 'TestCategory!=SqlIntegration'` | 27 passed; no failures or skips. |
| `dotnet test DamageAssessment.slnx --no-build` with local Docker Desktop Linux engine | 62 passed; no failures or skips. The full run used SQL Server via Testcontainers; 35 cases were not in the fast run. |
| Isolated cold Compose start from the tracked files at `8eade15` | Used a separate project, loopback port and fresh volume; the migrator exited 0. Health, readiness and OpenAPI each returned 200. Creation returned 201, replay returned 200 with the same ID, and the local fake receiver acknowledged the creation event with 204. The review stack and its volume were removed. |
| `git diff --check` | Passed before writing this report. |

## Follow-up implementation

- The first focused regression run on the original production code failed all four new cases. A malformed property name already produced 400 in the particular test, but did not report the malformed name as a body-level error; the initial static prediction of 500 for that input was not reproduced. The oversized-body case did reproduce 500 instead of 413. Both invalid signing-key cases demonstrated that startup accepted invalid configuration. After the fixes, the same four cases passed.
- JSON property names are now checked at the body parsing boundary. Server-reported request errors preserve their status and correlated Problem Details; 413 is documented in OpenAPI. Authorization and version preconditions still run before reading the body. The signing key is validated before building the host; the existing local random-key fallback remains in `CursorCodec`.
- Added direct SQL coverage for stale snapshots, the unique business key, and create rollback, plus a pagination scenario with a late insert that sorts behind the cursor. Kept the existing HTTP race tests. No production persistence or notification behavior changed.

## Final verification after follow-up

- Build: `dotnet build DamageAssessment.slnx` succeeded with zero warnings and errors.
- First full run: 69 passed, 1 failed. The expanded oversized-body test reused a connection after an early 401 response; Kestrel could close it while draining the unread body, resulting in `ResponseEnded` on the next request. The test now uses independent connections and `Expect: 100-continue`; all original status and side-effect assertions remain. The focused case passed after this adjustment. No additional application fix was needed.
- Final full run: `dotnet test DamageAssessment.slnx --no-build --logger 'trx;LogFileName=review-followup-final.trx' --results-directory artifacts/verification/review-followup` with local Docker Desktop Linux engine. **70 passed, 0 failed, 0 skipped**, including 40 SQL integration cases and 30 fast cases. The TRX was parsed and confirmed all 70 executed and passed. Loopback health, OpenAPI and actual HTTP integration tests passed. Compose was verified on the original reviewed commit; the container image was not rebuilt after the follow-up.
- Residual limits remain as documented: no live process-kill drill, no multi-host load test, no atomic configuration revision guarantee, bounded notification slots. Transport failures before a response can be written cannot always be converted to Problem Details.

## Before submission

- Confirm the recipient can open the final Git link or provide an archive with `.git`. The local tracking ref matched the original reviewed commit; recipient access was not checked. Follow-up changes have not been committed or published.
- Include project-specific plans and agent instructions actually used, as requested by the task. The local `.opencode` directory is untracked; do not blindly package local tool state or unrelated documents.
- AI used for independent API and SQL review, test authoring, and focused fixes. A review prediction of HTTP 500 for the malformed property-name regression input was too broad: the baseline returned 400 but lacked the expected body-level error. The focused run caught that distinction. Previously verified implementation-stage AI mistakes remain in the root README.
