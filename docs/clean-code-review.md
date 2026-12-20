# Clean Code Review

**Scope:** Production C# and tests, by code inspection. This review did not run the service or reproduce the pagination configuration issue. The former `Domain/Models.cs` has been split into six focused files on disk. The items below are still candidates.

## Fix first

1. **Validate the pagination signing key at startup.** [IntakeApp.cs:23–29](../src/Intake.Api/Api/IntakeApp.cs#L23-L29) and [CursorCodec.cs:17–38](../src/Intake.Api/Api/CursorCodec.cs#L17-L38) both handle missing keys. The codec is resolved when listing requests ([IntakeEndpoints.cs:144–149](../src/Intake.Api/Api/IntakeEndpoints.cs#L144-L149)), while readiness checks only SQL ([SqlReadiness.cs:15–24](../src/Intake.Api/Host/SqlReadiness.cs#L15-L24)). A malformed configured key can therefore surface as a list failure after readiness succeeds. Give key parsing one owner, validate it before serving requests, and preserve the documented local fallback and shared-key behavior. Add a focused startup test.
2. **Always attempt cleanup of the test database.** In [SqlServerIntegrationTests.cs:161–201](../tests/Intake.Tests/SqlServerIntegrationTests.cs#L161-L201), a host disposal exception can skip the catalog drop. This can leave a test database on the explicit local SQL instance. Attempt host disposal and guarded catalog cleanup independently; preserve the original error and retain the generated-name check.

## Small follow-up refactors

3. **Name and pin the persisted document bits.** [AssessmentRules.cs:31–50](../src/Intake.Api/Domain/AssessmentRules.cs#L31-L50) uses numeric literals as if they were local implementation details, but [SqlAssessmentStore.cs:315–327](../src/Intake.Api/Persistence/SqlAssessmentStore.cs#L315-L327) compares the mask on replay. Name the existing bits and test their exact values. Do not change their numeric values or the public document names.
4. **Name the phases of intake and dispatch.** [SqlAssessmentStore.cs:53–120](../src/Intake.Api/Persistence/SqlAssessmentStore.cs#L53-L120) uses `savingRoot` to separate order-key conflicts from later write errors. [OutboxDispatcher.cs:49–99](../src/Intake.Api/Notifications/OutboxDispatcher.cs#L49-L99) combines claim, delivery, retry calculation, and acknowledgement. Extract focused private helpers when touching those methods; keep transaction boundaries and conditional SQL intact. Document that a `true` dispatch result means a claim was made, not that delivery succeeded.
5. **Keep tests independent of implementation details that may change.** [MigrationAndWireContractTests.cs:20–23](../tests/Intake.Tests/MigrationAndWireContractTests.cs#L20-L23) requires exactly two migrations; assert the baseline order and allow new migrations. In [AssessmentRuleTests.cs:10–24](../tests/Intake.Tests/AssessmentRuleTests.cs#L10-L24), use explicit expected transitions instead of repeating the production switch.

**Keep:** the ordered HTTP preconditions, small pure routing rules, database-enforced uniqueness and version checks, and atomic audit/outbox writes. The real-SQL tests cover the important failure paths. These fixes do not need a new architecture layer.
