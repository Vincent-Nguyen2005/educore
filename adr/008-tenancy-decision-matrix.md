# ADR-008: Reassess tenant data isolation for the .NET system

**Status:** Proposed, 04/12/2026. Stakeholder approval is required before replacing ADR-001. This ADR evaluates the current .NET shared-schema implementation; it does not authorize migration of the Python prototype.

## Context and drivers

EduCore currently has two implementations: the Python prototype uses one PostgreSQL database and login role per tenant (ADR-001), while the .NET API uses one database with `TenantId`, transaction-local context and PostgreSQL FORCE RLS (ADR-007). The target includes about 50 tenants, exam submission bursts, per-tenant restore, and runtime onboarding. A missing tenant predicate must not expose another tenant. Neither option alone prevents a privileged operator, compromised database owner, or wrong credential mapping from accessing data.

## Options

1. **Database per tenant:** separate database and login role on shared PostgreSQL compute; per-tenant migrations and bounded pools.
2. **Schema per tenant:** separate schema and role; explicit schema selection and per-schema migrations.
3. **Shared schema with RLS:** tenant keys on every table, FORCE RLS, unprivileged application role, transaction-local tenant context, composite tenant foreign keys.
4. **Hybrid:** shared schema for ordinary tenants; dedicated database for tenants with higher isolation or load needs. Requires two tested execution paths and a migration mechanism.

## Weighted decision matrix

Scores are relative design estimates from 1 (weak) to 5 (strong), not measured test results. Weighted total is out of 500. Weights give isolation and exam burst the largest influence because a leak or lost exam submission has higher impact than routine deployment effort. Operational cost and migration complexity still matter at 50 tenants. The hybrid score includes the cost of maintaining both paths.

| Driver | Weight | Database/tenant | Schema/tenant | Shared + RLS | Hybrid |
|---|---:|---:|---:|---:|---:|
| Isolation under missing predicate / wrong context | 25 | 5 | 3 | 4 | 4 |
| Operational cost at 50 tenants | 15 | 2 | 3 | 5 | 2 |
| Migration complexity | 10 | 2 | 3 | 5 | 1 |
| Per-tenant backup and restore | 15 | 5 | 3 | 2 | 4 |
| Noisy-neighbor and exam-burst control | 15 | 3 | 3 | 2 | 4 |
| Tenant onboarding | 10 | 2 | 3 | 5 | 2 |
| Security and credential blast radius | 10 | 5 | 3 | 3 | 4 |
| **Weighted total** | **100** | **365** | **300** | **365** | **320** |

Database isolation scores 5 for a missing predicate because an unprivileged role cannot connect to another tenant database; it still depends on correct control-plane credential mapping. Shared RLS scores 4 because tested policies reject missing predicates, but wrong session context or a new table missing RLS remains a risk. Schema separation scores 3 because `search_path` and grants are easy to misconfigure. Shared RLS scores 2 for per-tenant restore because selective export/import and relationship validation are harder than restoring a database. Exam-burst scores reflect likely pool and contention behavior, pending load measurements. A hybrid can relocate a large tenant but doubles migration and testing paths.

## Decision and consequences

**Provisional implementation for the .NET validation branch: shared schema with FORCE RLS.** The matrix ties it with database per tenant at 365. This does not supersede ADR-001 without stakeholder confirmation and QA evidence. Keep the Python database-per-tenant baseline intact. The current .NET implementation remains an evaluated candidate, not an approved architecture migration.

Required controls: every tenant table has a composite tenant key, tenant-scoped foreign keys and indexes, FORCE RLS with separate SELECT/INSERT/UPDATE/DELETE policies, an application role without ownership or BYPASSRLS, transaction-local context, auth claim/host/membership checks, and automated raw SQL plus pooled-connection tests. A new table without these controls fails review. The database owner and bootstrap credentials must never be used by the API.

Open risks: app code can set an arbitrary tenant context if identity checks fail; missing RLS on a future table can leak data; restore of one tenant is operationally complex; shared DB and queue allow noisy neighbors. Mitigate with membership checks, migration checks, tenant-aware queue and cache keys, bounded worker fairness, per-tenant rate limits, restore drills and load tests. These are requirements, not claims of completed protection.

## Validation and revisit conditions

Evidence as of 04/12/2026: `tests/EduCore.RlsTests` verifies the application role, FORCE RLS and direct SQL on 14 tenant tables, with physical connection reuse. HTTP JWT/CRUD isolation, exam submission, grading A/B and dynamic Tenant C onboarding pass their focused tests. The .NET stack persisted 8,000 acknowledged submissions with no duplicate in one local 8,000/60 run, but actual send completion took 80.77 seconds and p95 was 2.74 seconds, missing both targets. No corresponding database-per-tenant test with the same .NET workload exists, so this result does not justify changing the tied matrix scores. Per-tenant restore, 50-tenant onboarding and noisy-neighbor measurements remain pending. Revisit this ADR if any cross-tenant access occurs, per-tenant restore fails its recovery target, exam burst misses its threshold, a regulated tenant requires stronger physical separation, or operations at 50 tenants invalidate the cost estimates. Record stakeholder approval and measured evidence before changing this status to Accepted.

## Tie-breaking criteria and rationale

The 365/365 tie is not resolved by changing weights or treating estimates as measurements. For this student implementation, the existing .NET shared-schema migration, 17 passing RLS assertions, one migration stream and low marginal cost for a new tenant favor continuing the shared-schema validation branch. Database-per-tenant has the stronger default boundary for an omitted predicate and easier tenant restore, and remains the Python baseline. Neither implementation has a verified 50-tenant migration, exam-burst result, noisy-neighbor limit or tenant restore drill. The shared-schema preference is therefore operational and provisional, not a claim that it is more secure or faster.

Positive consequences: a single schema migration, fewer per-tenant pools/credentials, and potential onboarding without database creation. Negative consequences: every tenant table and background path must preserve RLS context; one shared database can become a contention point; tenant-specific restore needs selective copy and validation. A hybrid remains an option for a large or regulated tenant, but only after dual-mode routing, migration and rollback are implemented and tested.

## Migration and backup strategy

Use expand-contract migrations: add nullable columns/new tables and RLS policies first; deploy readers and writers that understand both versions; backfill in tenant-scoped batches; validate counts and policy coverage; only then remove old columns. Run on a test copy, monitor locks and database connections, and rehearse rollback before production. `003_exam_submission.sql` is an expand-only migration applied to the local .NET database; the Python databases were not modified. A schema migration must fail review if any tenant table lacks FORCE RLS, a four-operation policy set or composite tenant foreign keys.

For shared-schema tenant backup, export a transaction-consistent snapshot filtered to one tenant, including the dependency graph and formula/plugin configuration. Restore into a separate test database first, validate FK integrity, row counts, login and A/B isolation, then plan any controlled production import. This selective backup/restore has **not** been implemented or measured. Until it is, database-per-tenant retains a material recovery advantage.

## Phase 4 validation note (04/12/2026)

Three measured 8K/55s shared-schema runs acknowledged all 8,000 requests within 60 seconds at p95 1.45–1.75 seconds with zero receipt loss or duplication, after the submission hot-path change. An 8K/5s spike failed with 4,697 client errors. These results do not justify changing the weighted tenancy scores: database-per-tenant was not measured under the same workload, and tenant-selective restore remains pending. The decision stays provisional. See [Phase 4 report](../docs/phase4-report.md).
The subsequent concurrent-tenant benchmark found Tenant A p95 rising from 109.30 ms alone to 11,657.43 ms while Tenant B scheduled 2,000 submissions in 10 seconds. This is evidence of a noisy-neighbor problem in the current shared deployment, though not a direct comparison with database-per-tenant. Preserve the provisional matrix scores until a mitigation and comparable measurements exist.

## Phase 4 Part 2 evidence (04/12/2026)

A bounded per-tenant admission gate reduced A p95 from 11.33s to 1.64s under a concurrent B 2,000/10s load. A's final standalone p95 was 55ms, so latency still worsened about 30× with B. B accepted all 2,000 requests with no lost or duplicate receipt. The final 8K/55s regular run accepted all 8,000 before 60s at p95 503ms, but 8K/5s burst still failed (4,435 ACK, four persisted without client ACK). See [measured report](../docs/phase4-part2-report.md). A shared PostgreSQL deployment still has resource coupling; FORCE RLS addresses row visibility, not compute fairness. There is no equivalent database-per-tenant .NET benchmark or tenant-selective restore drill, so the weighted scores and Proposed status remain unchanged. Consider hybrid/dedicated placement when a tenant's measured load or recovery target cannot be met on shared resources, after a tested migration and rollback path exists.
