# 05. Acceptance criteria and requirements traceability

These are test cases, not execution results. ★ marks the minimum explicitly requested on page 10 for implemented features. Other rows trace requirements from other pages or project decisions. Page numbers in the table refer to the technical task.

## Test setup

Run one `dotnet test` command using NUnit, `WebApplicationFactory`, and `Testcontainers.MsSql`. Use the same EF migrations and seed as the running application. Freeze time at `2026-12-01T12:00:00Z`, with inclusive calendar bounds of `2023-12-01` and `2026-12-01`. Valid baseline: A, ORD-001, DE/EUR, 4200.50, Water, 2026-11-18, false, [CostEstimate, DamagePhoto]. Use separate order IDs plus an isolated database or controlled fixture for list/configuration changes. Do not substitute EF InMemory or SQLite.

For races, share a pre-send barrier and a SQL database but use independent `HttpClient` and `DbContext` instances and two hosts. Assert HTTP **and** database results via a fresh connection. Two hosts in one process cannot rule out a static lock; include a two-process smoke check. For the outbox, disable automatic dispatch, inspect committed rows in another context, and run controlled polling iterations. Use `FakeTimeProvider` instead of sleeping for retries, barriers at both receivers, and a test deadline for hangs. Model lost acknowledgements and expired leases for crash recovery, with a separate process-level smoke test if time allows.

| ID / source pp. | Scenario | Expected result |
|---|---|---|
| ENV-01 / 1–2 | Cold Compose, restart with the same volume, two replicas | No manual steps; 2 tenants, 3 countries, 6 permissions, 3 always-expert rows, B-DE override, and both URLs. Restart preserves configuration |
| ENV-02 / 2 | OpenAPI, health, success and 4xx logs | Auth, ETag/If-Match, filters, and errors documented; per-request correlation; no secrets |
| AUTH-01 / 2,9 | Missing and invalid keys with malformed JSON | 401, no disclosure |
| AUTH-02 ★ / 2,7,10 | A and B simultaneously use the same externalOrderId. A addresses B through GET, history, documents, and transitions | Both create with 201 and distinct IDs; cross-tenant access returns 404; list contains only A; B is unchanged |
| VAL-01 ★ / 3–4,8–10 | Multiple field errors including invalid types in parseable JSON | 400 with implicated fields; no request, audit, or outbox rows |
| VAL-02 / 3,8–9 | Truncated JSON, array root, numeric enum, amount as string | Consistent Problem Details and code; unreadable JSON uses "$" |
| VAL-03 / 3–4 | Trimmed IDs of length 1/64/65 and zero; null required fields; unknown fields; nullable optional fields | Lengths 1/64 pass; 65/empty/required null return 400; unknowns ignored, optionals default |
| VAL-04 / 3–5 | All three currency pairs, lowercase input, wrong currency, country disabled for A but enabled for B | Accept only exact tenant configuration |
| VAL-05 / 3,5 | 0/-1/0.001/0.01/4200.5/4200.50/1.230/1e-3/1.23e0 and outside decimal(28,2) | No rounding or 500; chapter 02 rules apply; 4200.5 and 4200.50 are equivalent |
| VAL-06 ★ / 3,10 | Day before and on the three-year boundary; today, tomorrow, invalid date, and date-time | Only dates within the calendar range and exact format; separate leap-day case |
| VAL-07 / 3–4,6 | 20 and 21 duplicate elements; null, numeric, or wrong-case array element | Limit counts duplicates; invalid values return 400 |
| RTE-01 ★ / 4–5,10 | Emergency, threshold, Fire, and complete documents together; remove rules one at a time | First match wins, with exact route/reason/status |
| RTE-02 ★ / 4–5,10 | A-DE 9999.99/10000; B-DE 4999.99/5000; AU 11999.99/12000; US 14999.99/15000 | Expert at threshold, automatic below it with documents; A and B differ on 5000 DE |
| RTE-03 ★ / 4–5,10 | Fire and Storm for A/B below threshold with complete documents | Fire goes to expert for both; Storm only for B |
| RTE-04 ★ / 4,6,10 | [], photo only, financial document only, financial document + photo | Both missing requirements in order, first single requirement, second single requirement, then AutomaticReview |
| CFG-01 / 4–5 | Change thresholds and types, add a country and tenant as data, then deactivate | No redeploy. Original route stays. Replaying a request invalid under new rules returns 400; GET still returns 200 |
| IDE-01 ★ / 5,8–10 | Trim, order and duplicates, decimals 4200.5/4200.50, then an ID with different case | First 201+Location+ETag; replay 200, same id/time and no writes; different case creates another row |
| IDE-02 ★ / 5,8,10 | Same ID with another valid field value; then malformed body | 409 + externalOrderId or 400, respectively |
| IDE-03 / 5–6 | Change documents/status, replay the original POST and then POST the current documents | Original replay 200 with current ETag/status; latter returns 409 |
| RACE-01 ★ / 5,10 | 32 identical POSTs across two independent hosts | 1×201 and 31×200, one ID, one persisted request, one audit/event |
| RACE-02 / 5,8 | 16+16 POSTs of the same key with two different valid snapshots | 1×201, 15×200, and 16×409; no assumption about the winner |
| LIFE-01 ★ / 6–7,10 | Add photo, change threshold, then add Invoice | Photo changes ETag and audit but no event. Completion goes directly to Open/AutomaticReview, uses the late-document reason, and emits one event |
| LIFE-02 / 6–8 | Append to the limit and beyond in Open and InReview | 20 allowed, 21→400. At success, route/status unchanged, audit +1, no new event |
| LIFE-03 ★ / 6,8–10 | Matrix of 5 states × 3 known actions; unknown type and terminal document append separately | Chapter 02 applies; 409 includes trigger and status; unknown action→400 |
| PRE-01 ★ / 6–7,9–10 | Combine foreign ID, missing key/If-Match, stale ETag, broken JSON, and terminal state | Priority 401→404→428→412→400→409; no side effects |
| RACE-03 ★ / 6–7,10 | Start vs Cancel on the same version; two requests racing for the 20th document | Exactly one 200, loser 412, one audit row, and an event only for a status change |
| AUD-01 / 7–8 | Create, partial and complete document append, Start, Complete at equal timestamps; then failures and replay | Five before/after rows in Revision order, four events, and no extras |
| GET-01 / 6–7,9 | GET, list item, successful command, and replay | Consistent projection, exact UTC time, current ETag |
| PAGE-01 ★ / 7,10 | 127 A records at the same time, pageSize=17, A and B inserts between pages, different API replicas | Original IDs in order, none skipped or repeated; no late inserts; fresh scan sees A but not B; last cursor null |
| PAGE-02 / 7 | Sizes 50/100/101/0; [from,to); exact compound filters and boundaries; invalid/foreign cursor; changed filters | 400 or exact results per contract, no other tenant's data |
| PAGE-03 / 7 | Hold an uncommitted insert at a barrier, start another for the same tenant, then read the first page | No late commit leaks into the watermark; tenant A writes serialize while B is independent |
| EVT-01 ★ / 7–8,10 | Worker disabled, create and transition, injected outbox insert failure | Successful writes include the event; failure rolls back request+audit+event. A mutation without a status change has no event |
| EVT-02 ★ / 8,10 | Fake 503→204 with a virtual clock | No early retry; same eventId/body after the due time; Delivered with no further attempts |
| EVT-03 / 8 | 302 that would redirect to 204, 4xx, timeout, disconnect, five failures | No redirect, four increasing delays, Failed retained, no sixth attempt |
| EVT-04 / 8 | No URL; separately, blocked receiver A and responsive B | NotApplicable with no POST; B delivers before A is unblocked |
| EVT-05 / 8 | Two workers racing; stop after commit or after acceptance before ACK | One lease, recovery after expiry, same EventId, stale acknowledgement cannot overwrite the result |

## Readiness and handoff

- From a clean checkout, check `git status` and `git log`, then run restore/build/test and `docker compose up`. Record SDK, Docker, SQL image, platform, commands, observed outcomes, and gaps. Do not publish secrets.
- Inspect OpenAPI and demonstrate: A creates a manual-review request with no documents, adds a photo and estimate, receives 412 on a stale Start, starts with the current ETag, and replays the original POST to get InReview. B receives 404. Show history and an event delivered after a 503, plus correlation logs and SQL invariants.
- The README covers prerequisites, startup, migrations, sample curl/PowerShell requests, demo keys, codes/reasons/triggers, transactions, idempotency bounds, cursors, event ordering, test levels, trade-offs, production limits, and honest AI use.
- For final submission, prepare an accessible Git link or an archive containing `.git`, source, tests, and README. The recipient is named in the task. This plan does not authorize submission.
