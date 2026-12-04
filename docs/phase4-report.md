# Phase 4 execution report — 04/12/2026

This report records work actually run on the local Docker Desktop stack. The Python prototype and existing Phase 3 code were preserved. No commit or push was made.

## QA-02 browser offline recovery

The first browser trial reproduced the defect: an answer saved in `localStorage` survived a network outage, but `page.reload()` returned `ERR_INTERNET_DISCONNECTED`. The frontend had no offline app shell. The fix installs a build-versioned Service Worker that precaches `/` plus the exact hashed JS/CSS references in the generated HTML before activation. Navigation falls back to cached `/`; only `/assets/` requests use the static asset cache. The worker never handles `/api` or `/api/*`, and activation deletes only older `educore-shell-*` caches. The build script derives the cache version from generated HTML and worker content. JWT and login responses are never placed in Cache Storage.

The login response now returns the authenticated tenant and student IDs. Local draft/view keys contain tenant ID, student ID, exam ID and attempt ID; the last-attempt pointer is also scoped to tenant and student. A saved Student session is restored from tab `sessionStorage` only until token expiry. Logout removes the saved session; drafts remain for the same student to resume after login. The local draft may contain exam content and answers in plain `localStorage`: this is a shared-device/XSS confidentiality risk, and the design must be reviewed before production. It is separate from Service Worker caching.

Browser trial on `http://127.0.0.1:5174/`, fresh Tenant A attempt `6793109e-b5e1-4006-999f-08db2c4028c7`:

1. Service Worker controller active, cache `educore-shell-1ad1154346f8d60f` had `/` and two `/assets/` URLs only.
2. Typed `online answer QA02`; local revision 1 synchronized to server revision 1.
3. Browser context went offline; typed `offline answer QA02`, local revision 2. Offline reload succeeded in 0.4 seconds and restored that answer with the Service Worker still controlling the page. An offline PUT failed as expected.
4. Reconnected; automatic retry synchronized server revision 2. Submitted through the UI and received receipt `7714a784-87c0-49cd-a9f1-3aababb3e209`.
5. PostgreSQL query through `database/tests/qa02-offline-check.sql` returned revision 2 with the offline answer, status `Submitted`, **1 submission and 1 receipt**. For this trial: 0 missing acknowledged submissions, 0 duplicate submissions.
6. After logout and login to a different Tenant A student, that student's own attempt was shown and the new exam was absent. After login to a Tenant B student, the attempt field was blank and the Tenant A exam absent. Entering Tenant A's attempt ID returned HTTP 404 and no cached Tenant A view.
7. A fresh tab had no saved login session. Logging in as the original student restored the scoped local answer and receipt. This checks a new tab, not a full browser process close/reopen.
8. After deploying a changed build, browser update replaced the old cache with `educore-shell-0f4b405997e7bdb8`, containing `/`, new hashed JS and hashed CSS. No API URL was present in either cache.
9. A direct POST to submit an expired earlier attempt returned HTTP 409. The server checks the deadline; UI disabling alone was not used as evidence.
10. In a separate Tenant B attempt, the server first saved revision 3 with `newer server answer`. A stale browser draft at revision 1 received the higher server revision, showed a conflict, and its Submit action did not send a receipt. Reopening loaded revision 3 and the server answer. The exam integration test also verifies `applied=true` for a new autosave and `applied=false` for a conflicting equal revision.
11. After the final frontend build, an active Student tab with its stored expiry moved into the past returned to login within the 15-second expiry check. The stored session was removed. The Service Worker rotated to `educore-shell-08d03161c176abba` and removed the older shell cache.

**QA-02 remains In Progress.** Browser process close/reopen, crash precisely between database commit and HTTP acknowledgment, measured RPO for every crash point, and simultaneous offline/device edits have not been exercised. The API restart RTO 9.29 seconds and broker/worker outage trials remain documented in the Phase 3 report. A server reply with a newer autosave revision now stops local submit and asks the student to reopen; a 409 deadline response stops repeated autosave retries.

## QA-01 performance work

See [bottleneck analysis](phase4-bottleneck.md) and raw `results/qa01-dotnet-*.json`. The publisher was separated from the API, outbox confirmation updates were batched, and migration `007_submission_hot_path.sql` consolidates submission checks/writes in one PostgreSQL function. Submission now sets tenant context and calls the function in one SQL statement, with PostgreSQL's transaction-local setting. The load runner now captures request timings and reconciles receipt ID sets with PostgreSQL.

Publisher separation alone regressed 4K/30s to 65.28 seconds (p95 4064 ms). After the database hot-path work, three independent 8K requests scheduled in 55 seconds each had all 8,000 ACK within 60 seconds, p95 1745/1453/1626 ms, 8,000 matching processed receipt IDs and zero lost/duplicate. Raw files: `qa01-dotnet-8000-55-ebe738c7d306.json`, `qa01-dotnet-8000-55-165c921bb782.json`, `qa01-dotnet-8000-55-d665557ec6ac.json`. An 8K/60 schedule still completed at 60.11 seconds with 7,972 ACK within 60 seconds (p95 1738 ms). A separate 8K/5s spike produced only 3,303 acknowledged/processed and 4,697 client errors, with p95 among accepted requests 20,130 ms. This **fails** the burst requirement. QA-01 remains Fail/In Progress; no capacity increase is claimed from the regular-load passes alone.

## Regression run

`dotnet build EduCore.slnx --no-restore`: PASS, 0 warning/error. `npm.cmd run build`: PASS; generated HTML/hashed JS/CSS and stamped Service Worker. `scripts/start-dotnet-stack.ps1`: PASS; net-db, net-api, net-web, net-rabbit, net-redis, net-publisher and net-worker running. `dotnet test EduCore.slnx --no-restore`: 6/6 PASS. `tests/integration-exam-dotnet.ps1`: PASS, including idempotent retry and processed receipt. `tests/integration-dotnet.ps1`: PASS JWT, CRUD and A/B isolation. `tests/run-rls-dotnet.ps1`: 19 assertions PASS with physical connection reuse. SQL migrations 001–007 applied by the stack script.

## Remaining Phase 4 work

### Noisy-neighbor measurement

The load runner was extended with a tenant parameter and built with zero warnings/errors. In an isolated baseline, Tenant A sent 100/10s: 100 ACK and processed, p95 109.30 ms, all 100 ACK inside 10 seconds, no loss/duplicate (`qa01-dotnet-100-10-444f7f417a27.json`). In a concurrent trial, Tenant A again sent 100/10s while Tenant B scheduled 2,000/10s. A acknowledged and processed all 100, but p95 rose to 11,657.43 ms, only 65 ACK arrived within 10 seconds, and last ACK arrived at 18.73 seconds (`qa01-dotnet-100-10-200e4c198ca4.json`). B acknowledged and processed all 2,000 with p95 12,952.12 ms and last ACK 26.65 seconds; only 454 requests started within the scheduled 10 seconds due client/server backpressure (`qa01-dotnet-2000-10-95a5fced68fb.json`). Both runs had zero lost ACK and zero duplicate attempts. This single local comparison shows a serious latency coupling; it is **not** a fairness PASS or a calibrated production limit. The test used separate .NET load processes started together, so exact start alignment was not synchronized to a shared clock.

QA-03 still needs membership revocation and loaded-pool verification. QA-04 still needs a production plugin contract and failure injection. QA-05 still needs plugin defaults/failure injection and its full acceptance duration. Tenant-selective backup/restore remains pending. Noisy-neighbor is now measured and **Fail**, with mitigation/remeasurement pending. ADR-008 remains provisional because database-per-tenant and shared RLS tie in the decision matrix, and restore/fairness evidence is unfavorable or missing. The 5 Quality Attribute Scenarios are **not all complete**. No task was marked Done solely on the basis of this report.
