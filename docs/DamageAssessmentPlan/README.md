# Damage Assessment Intake Service: design and implementation plan

Open [index.html](index.html) to read the package in a browser. For printing or offline review, use the [Architecture Atlas (PDF)](Architecture-Atlas.pdf).

**Status:** this package records the planning decisions. For the implemented service and actual test outcomes, see the [project README](../../README.md) and [final results](../DamageAssessment-Results.html). The source is the 11-page *Technical Task: Damage Assessment Intake Service*. Technical task page numbers refer to that original document.

## What the service does

A multi-tenant HTTP API receives applications from insurers, records an initial routing decision, manages statuses and audit history, and sends events asynchronously. The design uses ASP.NET Core Minimal API, EF Core, SQL Server, and NUnit with a real database. The API and worker share a host and image; the one-shot migrator and seed use that same image. There is no frontend or broker.

**Key guarantees:** the database rejects duplicate external order IDs within an insurer; conditional writes prevent two updates from both succeeding on one version; state, audit, and required event writes commit in one transaction. Receivers should deduplicate webhook delivery by `eventId`. Existing decisions are not recalculated against new rules. Adding the missing documents can move only `AwaitingDocuments` to `Open` with `AutomaticReview` under the late-document rule.

## Chapters

| Document | Contents |
|---|---|
| [01-implementation-plan.md](01-implementation-plan.md) | Architecture, sequence of work, eight-hour time budget, exit criteria, and risks |
| [02-api-domain.md](02-api-domain.md) | API contract, validation, routing, and lifecycle matrices |
| [03-sql-concurrency.md](03-sql-concurrency.md) | Data model, transactions, races, and pagination |
| [04-webhooks-operations.md](04-webhooks-operations.md) | Outbox, retries, multiple workers, Compose, and operations |
| [05-acceptance.md](05-acceptance.md) | Requirements traceability, tests, and handoff criteria |
| [06-decisions-and-ai.md](06-decisions-and-ai.md) | Design decisions, references, AI use, and interview prep |
| [Diagrams](index.html#diagrams) | Context, request flow, ERD, lifecycle, CAS race, outbox, and pagination; editable DOT and SVG are in `diagrams/` |

This package complements rather than replaces the implementation, root README, and verified Git artifacts for handoff. The source task is dated December 7; its deadline is relative to actual receipt, which was not established here. Nothing was sent to the task recipient.
