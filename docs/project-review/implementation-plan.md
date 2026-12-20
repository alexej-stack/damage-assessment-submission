# Review follow-up plan

Scope: address the agreed API error handling and cursor startup checks, and strengthen the SQL regression tests without changing persistence or business rules. Source: the technical task (pp. 3, 5–10), [review findings](implementation-summary.md), and the [project plan](../DamageAssessmentPlan/README.md).

1. Add HTTP and startup regression tests; record baseline failures. Validate JSON property names at the JSON boundary, preserve client body-read status codes and correlated Problem Details, and resolve the cursor signing key before serving traffic. Keep authorization and ETag checks ahead of body reading. Document 413 in OpenAPI and README.
2. Exercise stale SQL snapshots in independent scopes, pagination with a late insert that sorts behind the cursor, database uniqueness independently of the application lookup, and rollback of a failed create-side outbox write. Preserve existing race tests.
3. Run the build and complete test suite using isolated SQL Server. Verify host startup via loopback and OpenAPI. Update README and the review summary with observed results. Do not commit or publish.

Out of scope: broader production hardening, configuration snapshot isolation, scheduler capacity changes, and redesigning the service.
