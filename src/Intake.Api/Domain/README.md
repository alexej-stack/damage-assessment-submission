# Domain

This layer owns the input rules, routing, the original request snapshot, and status transitions. It does not depend on EF Core or ASP.NET Core.

| File | Responsibility |
|---|---|
| [AssessmentRules.cs](AssessmentRules.cs) | Pure domain rules for routing, documents, and lifecycle changes |
| [TenantConfiguration.cs](TenantConfiguration.cs) | Per-tenant settings and country policies |
| [IntakeSubmission.cs](IntakeSubmission.cs) | Normalized intake input and the resulting routing decision |
| [Assessment.cs](Assessment.cs) | The assessment record, applied changes, and audit entries |
| [IntakeResult.cs](IntakeResult.cs) | Outcomes for a create or replay |
| [ListFilter.cs](ListFilter.cs) | List filters and keyset pagination boundaries |
| [IAssessmentStore.cs](IAssessmentStore.cs) | The domain-facing storage interface |
