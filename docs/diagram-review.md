# Diagram review against the technical task

Reviewed December 17, 2026 against `Technical Task Damage Assessment Intake Service.pdf`, pages 1–11. This is a design review; it does not report SQL or HTTP test results.

| Diagram | Review and qualifications |
|---|---|
| 01 · Context | Compose waits for SQL readiness, then for the one-shot migrator to exit successfully. The API and outbox worker are logically separate. The worker does not make HTTP calls inside a SQL transaction. OpenAPI, health, and correlation IDs are provided by the same HTTP host (pp. 1–2, 8). |
| 02 · Intake | Check the key before parsing the body or exposing order details. Validate against current country/currency configuration before checking for an existing key. Equivalence is based on the original snapshot; a `200` replay returns the current DTO and ETag. Creation writes the event in the same transaction (pp. 3–5, 8–9). |
| 03 · Lifecycle | A request enters `AwaitingDocuments` only through `ManualReview`. `LateDocumentsCompleted` switches directly to `AutomaticReview` without reapplying expert-routing rules. Document self-transitions change the version and audit history but emit no event. `Completed` and `Cancelled` are terminal. Only allowed transitions appear (pp. 6–8). |
| 04 · SQL ERD | Distinguish the composite tenant foreign keys from the request UUID, SQL `rowversion` from audit `Revision`, and the insertion sequence from the revision. Cross-check DDL, foreign keys, and indexes after merging the migrations (pp. 1–2, 5, 7–8). |
| 05 · CAS | Both clients use the **same corporation**, ID, and ETag; neither is trying to write another tenant's request. CAS and rollback leave no audit or outbox row for the loser. Auth, tenant lookup, header, body, and business checks precede `UPDATE` (pp. 6, 9). |
| 06 · Outbox | `Pending` / `Sending` / `Delivered` / `Failed` / `NotApplicable`; five recorded failures in total and four retry windows. The lease supports recovery from a crash after commit. A duplicate retains its `EventId`. Scheduling lets tenants make independent progress; there is no per-request ordering guarantee (pp. 7–8, 11). |
| 07 · Pagination | The insert watermark is tenant-scoped. The seek uses UTC with a unique tie-breaker, the cursor keeps the filters, the date range is [from,to), `pageSize` is 1–100, and `nextCursor` is null on the last page. The watermark bounds inserts only; changes to status or route can affect results (pp. 7, 10). |

`.dot` files are editable sources. SVG, HTML, and PDF are derived views. When a diagram changes, regenerate the views or label them as older versions. After integration, compare the ERD with the EF mapping, lease handling with the worker, and each diagram's claims with the real test fixtures.
