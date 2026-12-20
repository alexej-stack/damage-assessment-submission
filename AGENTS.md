# AGENTS.md

Development instructions for **Damage Assessment Intake Service**.

## Before you start

- For nontrivial work, read the attached technical task, if available, and the [project plan](docs/DamageAssessmentPlan/README.md). For code changes, find the current contract, invariants, and tests. If requirements disagree, document the discrepancy rather than filling gaps with assumptions.
- If Git is already set up, check the branch and working tree. Preserve other people's changes. Do not initialize a repository, commit, push, or open a pull request unless the user asks. For parallel work, give contributors separate scopes; separate worktrees are an option once Git is configured.
- Keep working notes in `docs/<task-slug>/`: `implementation-plan.md`, `implementation-summary.md`, and `source-documents.md` when there are multiple sources. Update only the affected material. In the summary, record what changed, what was verified, risks, and follow-up work. Do not add secrets, private documents, personal absolute paths, or temporary logs to the repository.
- Write project documentation in English. Preserve API identifiers, exact commands, test names, and literal error messages.

## Development

- Do not change the public contract based on assumptions. Enforce business invariants on the server. Keep the Api / Domain / Persistence / Notifications boundaries and prefer existing, simple patterns over abstractions that add no clear value.
- When fixing behavior, reproduce the problem with a focused test first where possible, then verify the fix. Say when a baseline comparison was not possible. Test money and UTC boundaries deterministically. Verify tenant scope, idempotency, compare-and-swap, and outbox concurrency against SQL Server, not only mocks.
- Run `dotnet build DamageAssessment.slnx` and `dotnet test DamageAssessment.slnx` for the affected slice. After changing host startup, verify HTTP over loopback and stop only processes you started. See the [README](README.md) for verified commands.
- Do not send webhooks to real destinations during development. Do not connect to a remote or shared database without explicit instructions. Isolate local migrations and tests. Do not add or log real keys.

## Before handoff

Briefly describe the changes, commands and observed results, unverified areas, known limits, and remaining risks. Record significant AI use, including a real mistake that was found and verified; do not invent an example.

## Provenance

Adapted from `uxrocket-core2/AGENTS.md`. It keeps the practices for documentation, testing, preserving other contributors' changes, and verifying startup. Rules for CPA/Blazor, ClickHouse/PostgreSQL, previous branches and environments, Memory Bank, and other external tools were removed because they do not apply here.
