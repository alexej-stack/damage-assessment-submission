# Postman collection verification

**Result:** one complete sequential run with Newman 6.2.3 against an isolated local Compose API with SQL Server after a warm restart. The run overrode the loopback port without modifying the environment file.

| Metric | Result |
|---|---:|
| Iterations | 1 of 1 |
| Requests | 21 of 21 |
| Assertions | 63 of 63 |
| Skips and errors | 0 |
| Exit code | 0 |

HTTP: `200 × 12`, `201 × 2`, `400 × 1`, `401 × 1`, `404 × 1`, `409 × 2`, `412 × 1`, `428 × 1`. All 4xx responses were expected. Both creates used fresh synthetic data. Raw responses and headers were not retained.

This was a functional check, not a load test. JSON and script syntax were also checked offline. Newman ran from the npm cache without a global installation.
