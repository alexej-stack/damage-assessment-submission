# 02. API, validation, and lifecycle

Source: technical task, pages 2–9. Items described as design decisions are this project's contract, not quotations from the task.

## Routes

Base path B = `/api/assessment-requests`. Each business endpoint uses one `X-Api-Key`, tenant scoping, and Problem Details. Document headers and parameters explicitly in OpenAPI, including the shape of manually parsed bodies.

| Method | Path | Success | Errors, in order |
|---|---|---|---|
| POST | B | 201 + Location + ETag; 200 + ETag for a replay | 401 → 400 → 409 different submission |
| GET | B/{id} | 200 + ETag | 401 → 404 |
| GET | B/{id}/history | 200, oldest-first array | 401 → 404 |
| GET | B | 200, items + nextCursor | 401 → 400 |
| POST | B/{id}/documents | 200 + new ETag | 401 → 404 → 428 → 412 → 400 → 409 |
| POST | B/{id}/transitions | 200 + new ETag | 401 → 404 → 428 → 412 → 400 → 409 |

**Enforcing that order:** accept `HttpRequest` rather than a bound DTO. Resolve the tenant, look up `(CorporationId, Id)`, check If-Match, then parse JSON. Parse IDs in the handler rather than using a route constraint if malformed IDs must follow auth → 404. Recheck the version with SQL CAS when saving. Never return 409 for a business predicate ahead of a 400 validation error. Correlation applies to all paths, including 4xx. Never log `X-Api-Key`.

### POST input and normalization

| Field | Validation | Replay comparison |
|---|---|---|
| externalOrderId | Required JSON string; `Trim()`; length 1–64 | Trimmed, case preserved, ordinal |
| countryCode | JSON string exactly matching an enabled tenant configuration | Exact string |
| currency | JSON string exactly matching the configured currency for that country | Exact string |
| estimatedDamageAmount | JSON number >0, at most two fractional digits after applying any exponent, without rounding | Exact decimal value; 4200.5 = 4200.50 |
| damageType | Water / Fire / Storm / Glass / Other as exact JSON strings | One enum value |
| incidentDate | JSON string exactly `yyyy-MM-dd`; `DateOnly`; UTC today.AddYears(-3) ≤ date ≤ UTC today | Date |
| isEmergency | JSON boolean, default false | false = missing = null |
| documents | Array of at most 20 entries, all exact strings from Invoice / CostEstimate / DamagePhoto / Other; repeats allowed | Set bitmask; order and repeats do not count |

Missing/null required fields are errors; optional fields take defaults. Ignore unknown properties. Fix property-name casing explicitly and reject repeated known JSON keys as ambiguous; repeated entries inside `documents` are a separate case. Do not enable global string-to-number coercion.

The JSON DOM collects independent field errors. For example, a numeric `externalOrderId`, an invalid `damageType`, and a future date give three errors in one response. If the country resolved but its currency does not match, flag `currency`. If the country did not resolve, still validate the currency's presence, type, and form, but do not claim a mismatch. Empty bodies, broken syntax, and non-object roots use `errors["$"]` because individual fields cannot be extracted reliably. Reject unsupported precision or magnitude before SQL without rounding or returning 500; document the implementation's upper bound.

For decimal scale, inspect the exact JSON number text, including exponent. Do not convert through double or let `TryGetDecimal` round before checking. Project rule: an effective scale above two returns 400, including `1.230`; `1.23e0` is valid and `1e-3` is not. Removing trailing zeros beyond two places would be a different decision. Compare replay equivalence only after validation. Test leap-day behavior defined by `DateOnly.AddYears`.

### Routing: first matching row wins

| Priority | Condition | route | routingReason | Initial status |
|---|---|---|---|---|
| 1 | isEmergency = true | ExpertReview | Emergency | Open |
| 2 | amount ≥ COALESCE(override, default) | ExpertReview | ThresholdReached | Open |
| 3 | damageType is in the tenant's always-expert set | ExpertReview | AlwaysExpertDamageType | Open |
| 4 | DamagePhoto AND (Invoice OR CostEstimate) | AutomaticReview | RequiredDocumentsPresent | Open |
| 5 | Otherwise | ManualReview | MissingRequiredDocuments | AwaitingDocuments |

Manual review returns missing requirements in order: `DamagePhoto`, then `InvoiceOrCostEstimate`, omitting any already met. Other routes return `[]`. Completing the document set later sets reason `LateDocumentsCompleted` without reevaluating rules 1–3. Seed: DE/EUR 10000, AU/AUD 12000, US/USD 15000; A: Fire; B: DE 5000 and Fire/Storm. Read database configuration on each create, keep it out of the router, and do not recalculate untouched requests.

### Mutations

| Current status | DocumentsAdded | Start | Complete | Cancel |
|---|---|---|---|---|
| AwaitingDocuments | Requirements still missing: same status. Complete set: Open, AutomaticReview | 409 | 409 | Cancelled |
| Open | Save; route/reason/status unchanged | InReview | 409 | Cancelled |
| InReview | Save; route/reason/status unchanged | 409 | Completed | Cancelled |
| Completed | 409 | 409 | 409 | 409 |
| Cancelled | 409 | 409 | 409 | 409 |

For append, `documents` is required and must be nonempty; null, missing, or `[]` returns 400. After the preliminary If-Match check, validate the input shape and 20-entry limit, then validate `existing.Count + incoming.Count` including repeats. If the combined limit is exceeded in a terminal state, 400 wins. Transition body: `{"action":"Start"}`, with exactly Start/Complete/Cancel; unknown values return 400. Cancelling an `AwaitingDocuments` request keeps its last route, reason, and missing requirements and emits the `Cancelled` status change. Repeating Start/Complete/Cancel is not an idempotent command: a stale version gets 412, and a prohibited transition with the current version gets 409.

Each successful mutation creates a new ETag, `UpdatedAtUtc`, and one audit row. Audit holds time, trigger, and before/after status and route; `Created` has null before-values. Exact triggers: `Created`, `DocumentsAdded`, `Start`, `Complete`, `Cancel`. Sort by request revision, not clock order alone. Failed attempts never enter history.

### Output

Required fields: `id`, `externalOrderId`, `status`, `route`, `routingReason`, `missingDocuments`, `documents`, `createdAtUtc`, `updatedAtUtc`. Include `countryCode`, `currency`, `estimatedDamageAmount`, `damageType`, `incidentDate`, and `isEmergency` so GET is self-contained; that is a design choice beyond the literal minimal example. Use UTC ISO 8601. Expose the version as an HTTP ETag, not a rowversion field in the ordinary body. Each list item includes `etag`, a string containing the header's literal quote marks. There is no list-wide ETag. Location is the relative URI `B/{id}`. The same detailed DTO is used for GET, POST 200/201, and successful transitions.

A strong ETag is a quoted Base64 string of the eight SQL rowversion bytes. Accept exactly one strong tag; `*`, `W/`, a list, or invalid syntax returns 412 under this application contract. This is narrower than the RFC and must appear in OpenAPI. Set `Cache-Control: no-store` on 428. Return `X-Correlation-Id`; accept only a short safe value or generate one, and use it in the structured log scope.

### Errors

Content-Type: `application/problem+json`. Base fields: `type` (stable URN), `title`, `status`, `detail`, `instance` (path without query or secrets). Extensions: `code` and `correlationId`. For 400, `errors` is a map from field names to arrays of messages; use indexed keys such as `documents[2]`. For 409, add only the safe external ID or `currentStatus` and `attemptedTrigger`, never another request's payload.

| Code | HTTP | Details |
|---|---:|---|
| unauthorized | 401 | Same response for a missing or unknown key |
| not_found | 404 | Do not distinguish unknown from another tenant's ID |
| if_match_required | 428 | Tell the client to reread the resource |
| precondition_failed | 412 | Tell the client to reread and decide whether to retry |
| validation_failed | 400 | `errors` also covers filters and cursor |
| external_order_conflict | 409 | externalOrderId |
| state_conflict | 409 | currentStatus, attemptedTrigger |
| internal_error | 500 | Keep exception, stack, and secrets out of the response; use protected diagnostics |
