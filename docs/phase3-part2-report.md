# EduCore Phase 3 Part 2 — implementation and measured results

**Date:** 04/12/2026. **Environment:** local Docker Desktop, PostgreSQL 16, .NET 10, React, RabbitMQ 4, Redis 7. Python prototype and its databases remain separate. ADR-008 remains **Proposed**.

## Scenario status

| Scenario | Acceptance criteria | Actual result | Evidence path | Status |
|---|---|---|---|---|
| QA-01 | 8,000 valid submissions/60s, p95 <=2s, no acknowledged loss/duplicates, drain <=5m | 8,000/8,000 HTTP 202 and processed, 0 lost/duplicate, drain 162.74s; actual send elapsed 80.77s, p95 2,737ms. A later burst attempt also missed its 5s window. | [load results](../results/qa01-dotnet-8000-60-31a5079f83d1.json), [runner](../tests/EduCore.LoadTests/Program.cs) | **Fail** for time and latency |
| QA-02 | Autosave <=5s, acknowledged RPO 0, API restart RTO <=60s | React local persistence and server revision autosave implemented; API restart RTO 9.29s with answer recovered. Worker and broker stop/start tests passed. Browser offline RPO and commit/ack crash windows not measured. | [exam integration](../tests/integration-exam-dotnet.ps1), [client](../frontend/src/StudentExam.tsx) | In Progress |
| QA-03 | App role and FORCE RLS; raw SQL SELECT/INSERT/UPDATE/DELETE isolation; missing context and pooled reuse | RLS assertions on 14 tenant tables, composite FKs, A/B concurrent requests and same physical connection pass. JWT mismatch and CRUD isolation pass. Membership revocation and pool under load remain. | [RLS runner](../tests/EduCore.RlsTests/Program.cs), [HTTP test](../tests/integration-dotnet.ps1) | In Progress |
| QA-04 | Tenant A 8.2, B 8.3; validation, versions, audit, rollback; plugin lifecycle | Grading integration passes A=8.2/B=8.3, invalid weights, version publish/rollback and historical snapshot. A real .NET plugin registry/runtime is not implemented. | [grading test](../tests/integration-grading-dotnet.ps1), [unit tests](../tests/EduCore.UnitTests/GradingTests.cs) | In Progress |
| QA-05 | Runtime Tenant C onboarding <=10m technical, isolation, idempotency, full workflow | CLI provisioned Tenant C in 18.68s without core redeploy; login, default grading, A/C isolation and repeat run pass. Plugin setup, fault injection and business 24h measurement remain. | [CLI](../src/EduCore.Provisioning/Program.cs), [test](../tests/integration-provisioning-dotnet.ps1) | In Progress |

## QA-01 raw measurements

The runner creates distinct real students, app users and attempts in the local test database, signs valid Student JWTs with the local test key, sends one submission per attempt, reconciles database rows and removes test rows after unambiguous drain. No Python baseline numbers are used for this table.

| Scheduled count / window | Accepted | Actual send elapsed | p95 / p99 of accepted HTTP responses | Processed / loss | Raw result |
|---|---:|---:|---:|---:|---|
| 100 / 10s (cold) | 100 | 10.07s | 3838 / 4132ms | 100 / 0 | [JSON](../results/qa01-dotnet-100-10-289afea3cb0e.json) |
| 100 / 10s (warm) | 100 | 9.96s | 110 / 148ms | 100 / 0 | [JSON](../results/qa01-dotnet-100-10-2cf1ea2f97fa.json) |
| 500 / 10s | 500 | 10.14s | 291 / 373ms | 500 / 0 | [JSON](../results/qa01-dotnet-500-10-791c1834c8d9.json) |
| 1,000 / 15s | 1,000 | 15.08s | 333 / 418ms | 1,000 / 0 | [JSON](../results/qa01-dotnet-1000-15-a4e1a376c6dd.json) |
| 4,000 / 30s | 4,000 | 40.14s | 2571 / 4058ms | 4,000 / 0 | [JSON](../results/qa01-dotnet-4000-30-1250c545870f.json) |
| 8,000 / 60s | 8,000 | 80.77s | 2737 / 4400ms | 8,000 / 0 | [JSON](../results/qa01-dotnet-8000-60-31a5079f83d1.json) |
| 8,000 / 5s, 200 connections | 8,000 | 86.46s | 3096 / 3587ms | 8,000 / 0 | [JSON](../results/qa01-dotnet-8000-5-f7f4daff927a.json) |
| 8,000 / 5s, 2,000 connections | 2,701 client ACK; 5,299 client errors/timeouts | 74.08s | 28,765 / 29,761ms | 2,713 persisted, 0 duplicates; **12 commits lacked client ACK** | [JSON](../results/qa01-dotnet-8000-5-01723c956cba.json) |

The first 5s run was client-limited and is not a valid burst result. In the 2,000-connection run, only 1,527 requests began and 2 received a 202 within five seconds. Error code `0` in that raw result aggregates client transport failures/timeouts. Twelve submissions committed despite the client not observing 202, so retry/status lookup with the stored idempotency key is essential. The raw result's `lost: -12` is a metric-sign bug in the first runner version; it means **12 persisted without client ACK**, not negative loss. The runner now records `lostAcknowledged` and `persistedWithoutClientAck` separately and retains ambiguous test rows for investigation on future runs. No 429 was observed in this burst: the API/client saturated before a useful backpressure response could be measured.

One sampled 4K load snapshot: API 38% CPU/174MiB, worker 73%/83MiB, PostgreSQL 55%/131MiB, RabbitMQ 75%/99MiB. One 8K snapshot: API 340%/184MiB, PostgreSQL 469%/142MiB, RabbitMQ 86%/170MiB. These are point samples, not averages or peak values. Docker reported an approximate 7.7GiB memory limit.

## Implementation and tests

- Migrations 003–006 were applied to the existing **.NET local database**. New exam, submission and grading tenant tables use composite tenant keys/FKs and FORCE RLS. The global tenant registry grants the application role SELECT only.
- `POST /api/exam-attempts/{id}/submit` commits submission, receipt and outbox together before 202. A confirm-enabled publisher sends persistent messages to a durable quorum queue; the worker commits status before ACK. The broker has a five-delivery limit and DLQ. Duplicate messages can be processed idempotently. Redis caches exam questions under a tenant-prefixed key; PostgreSQL is authoritative.
- `tests/integration-exam-dotnet.ps1` passed normal flow, broker outage, worker outage and API restart. API restart RTO was 9.29s; the answer revision and value survived. React localStorage behavior has not been browser-tested.
- `tests/integration-grading-dotnet.ps1` passed tenant formulas, invalid weights, publish/rollback, historical grade snapshot and cross-tenant denial.
- Tenant C is `c`, admin email `admin-c@example.local`; its password is stored only in ignored `.env.dotnet` as `TENANT_C_ADMIN_PASSWORD`. CLI repeated without creating a second tenant. Technical provisioning took 18.68s.

## Remaining work and limits

QA-01 needs throughput and latency tuning plus a burst-safe admission path; the current local result does not meet acceptance. QA-02 needs browser offline tests and worker crash windows. QA-03 needs membership revocation and pooled load. QA-04 still needs actual plugin lifecycle and fault isolation. QA-05 still needs failure injection, plugin setup, DNS and business-time evidence. Tenant-specific backup/restore, 50-tenant migration, noisy-neighbor measurements, full architecture diagrams and two real stakeholder interviews remain pending. No commit or push was performed.

## Final regression on 04/12/2026

`scripts/apply-dotnet-migrations.ps1` ran successfully against the existing database with no migration reapplied. `scripts/start-dotnet-stack.ps1` built and started the stack. `dotnet build EduCore.slnx --no-restore` passed with 0 warnings/errors; `dotnet test EduCore.slnx --no-restore` passed 6/6; `npm.cmd run build` passed. RLS 19/19 assertions on 14 tenant tables, JWT/CRUD integration, ordinary exam submission, grading and Tenant C provisioning integration all passed. Broker outage, worker outage and API restart variants passed earlier in this run. All six .NET containers (API, DB, web, worker, RabbitMQ and Redis) were running at final inspection; DB, RabbitMQ and Redis were healthy. Four original Python containers also remained running. The React client was built and served by nginx, but browser offline behavior was not exercised.

## API surface implemented locally

| Area | Endpoints |
|---|---|
| Health/version | `GET /health/live`, `/health/ready`, `/api/version`; OpenAPI `/openapi/v1.json` |
| Authentication | `POST /api/auth/login` |
| Academic CRUD | `GET/POST /api/students`, `/api/courses`, `/api/lecturers`, `/api/semesters`; `GET/PUT/DELETE /api/{resource}/{id}` |
| Exam administration | `POST /api/exams`, `/api/exams/{examId}/questions`, `/api/exams/{examId}/attempts`, `/api/student-accounts` |
| Student exam | `GET /api/exam-attempts/{attemptId}`, `PUT /api/exam-attempts/{attemptId}/answers`, `POST /api/exam-attempts/{attemptId}/submit`, `GET /api/exam-attempts/receipts/{receiptId}` |
| Grading | `GET/POST /api/grading/formulas`, `POST /api/grading/formulas/{version}/publish`, `POST /api/grading/preview`, `POST /api/grading/results`, `GET /api/grading/results/{id}` |

The exam and grading endpoints enforce role and tenant context. Tenant C onboarding is an operator CLI (`scripts/provision-tenant.ps1`), not a public HTTP endpoint. The local web is `http://127.0.0.1:5174` and API `http://127.0.0.1:8082`. See [README](../README.md) for startup and test commands. The AWS view is proposed only; no AWS resources were deployed.

## Change inventory

New files: migrations 003–006, exam/grading/messaging/cache/catalog services and routes, StudentExam UI, provisioning CLI/script, migration runner, load/RLS/grading/integration tests, ADR-008 and raw load JSON. Modified files: solution/project registration, domain entities/EF mappings, API startup/token claims, Docker Compose/DB init/start script, frontend shell, README, TASKS, quality scenarios, traceability matrix and threat model. Ignored `.env.dotnet` stores local credentials and was not staged. No code or data from the Python prototype was removed. No Git commit/push was performed.
