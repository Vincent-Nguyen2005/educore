# Admin live load demo — 05/12/2026

## What is running

The TenantAdmin dashboard at `http://127.0.0.1:5174/` now has a tenant-scoped QA-01 panel. The normal database counters refresh every 5 seconds; the load panel reads `GET /api/admin/load-demo` every second while visible. **Updated 09/12/2026:** the load runner writes progress snapshots and the final ADR-009 verdict to `public.load_test_runs` in PostgreSQL (migration 015, FORCE RLS per tenant, written as `educore_app` with the run's tenant context, no DELETE grant). Every API replica reads the latest run from there. The earlier file `results/qa01-progress-<tenant>.json` on a read-only Docker mount is no longer used. The endpoint requires TenantAdmin and validates the tenant from the authenticated request. The web page does not launch a stress test: the operator starts it from the local terminal, so a tenant admin login cannot be used to trigger 8,000 requests.

The panel separates generated/started requests, ACKs, client errors, starts and ACKs inside the 5-second window, p95, persisted submissions, duplicates, missing ACKed receipts, and persisted submissions without a client ACK. It labels the goal as failed unless **all 8,000 are ACKed inside 5 seconds**, p95 is under the original slide threshold of 1 second, and reconciliation is exact. The .NET QA document uses a 2-second p95 threshold; stakeholder approval is still needed to reconcile these thresholds.

## Actual 8,000/5s local run

Command: `powershell -NoProfile -ExecutionPolicy Bypass -File tests/run-load-dotnet.ps1 -Count 8000 -Seconds 5 -Tenant a -NoBuild` after building `tests/EduCore.LoadTests/EduCore.LoadTests.csproj`.

| Metric | Measured |
|---|---:|
| Run ID | `27b9428742f2` |
| Client tasks generated | 8,000 |
| Requests started inside 5 seconds | 3,320 |
| HTTP 202 ACK inside 5 seconds | 128 |
| HTTP 202 ACK by end of run | 4,243 |
| Client errors | 3,757 |
| p95 among ACKs | 25,034.63 ms |
| Total request phase | 44.63 s |
| Persisted/processed submissions | 4,255 / 4,255 |
| Lost ACKed receipt IDs / duplicate submissions | 0 / 0 |
| Persisted without client ACK | 12 |
| Worker drain | 59.03 s |

Raw evidence: [8K/5s run](../results/qa01-dotnet-8000-5-27b9428742f2.json) and [latest progress snapshot](../results/qa01-progress-a.json). Another run in this session, `0d7a99cdc06b`, also failed: 3,304 starts and 66 ACKs inside 5 seconds; 3,276 ACKs and 4,724 client errors overall. The runner exited 0 because it completed measurement, **not** because QA-01 passed. Both failed runs retain generated test rows for investigation because commits without client ACK make automatic cleanup unsafe. The normal admin counts therefore include those local load test rows.

The current API token bucket starts with 400 tokens and replenishes 200/s, while the local API/DB deployment has a finite connection pool and one API instance. This configuration cannot be accepted as proof of an 8,000-ACK/5s SLA. The runner also limits client concurrency to 2,000, so it did not put all 8,000 requests on the wire in the five-second window. Resolving the target requires a revised test driver, measured capacity and a scheduled scale/admission plan. Do not claim production capacity from this local result.

## Verification of the new view

- `dotnet build EduCore.slnx --no-restore`: success, 0 warnings/errors.
- `dotnet build tests/EduCore.LoadTests/EduCore.LoadTests.csproj --no-restore`: success, 0 warnings/errors.
- `dotnet test EduCore.slnx --no-restore`: xUnit 6/6 passed.
- `npm.cmd run build`: success.
- `tests/integration-dashboard-dotnet.ps1`: A student count +1, B unchanged; cross-tenant 403 and anonymous 401.
- `tests/run-admin-dashboard-browser.ps1`: headless Edge rendered run `27b9428742f2` and the measured load panel, observed automatic dashboard refresh; A token/B request 403, anonymous request 401.
- Tenant B admin login received `{"available":false}` with `Cache-Control: no-store`, so A's load result was not exposed to B.
- Small 10/2s run `9f64951e1140`: 10 ACK, 10 persisted, zero duplicate/lost ACK; confirmed runner progress file and API retrieval before the final 8K run.

The slide and DOCX in `deliverables/` were updated with the latest measured result. The original download slide remains unchanged. PowerPoint opened the deck, inserted a real admin-panel browser screenshot as slide 18, retained the closing page as slide 19, and exported a PDF. Slides 16–18 were viewed at 1280×720 with no text overflow. Word saved the final DOCX from the solution source, reopened it successfully and reported 5 pages / 1,955 words; a PDF was exported for review.
