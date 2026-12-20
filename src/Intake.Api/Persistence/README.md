# Persistence

SQL Server 2022 and EF Core. `IntakeDbContext` maps the `dbo` tables, and `SqlAssessmentStore` enforces tenant scoping and transactional writes. The API supplies UTC time as `DateTimeOffset`, which is stored in `datetime2(7)` and read with `DateTimeKind.Utc`.

- `InitialSchema` and `DemoSeed` are versioned EF Core migrations with explicit SQL. There is no `EnsureCreated` or schema generation at API startup. `--migrate-only` calls `MigrateAsync`. EF records migration history, so a normal restart does not reset seeded configuration.
- Add a new migration and update the EF mapping together when the schema changes. The current migrations are hand-written and do not use a generated model snapshot.
- Creation is serialized only within a tenant by updating its `LastIntakeSeq` in SQL. Threshold and routing rules apply to new orders; a replay is compared with the original normalized fields. The database independently prohibits a repeated external ID within the tenant.
- Mutations check `rowversion` in SQL. The revision, audit row, and outbox row where required all commit or roll back together. The client must explicitly supply the new version before retrying a stale write. Do not enable `EnableRetryOnFailure` without adapting these explicit transactions.
- Pagination is bounded by the recorded `LastIntakeSeq` and continues from `(CreatedAtUtc, IntakeSeq)`. That bounds inserts; it does not snapshot status or route across HTTP pages.
