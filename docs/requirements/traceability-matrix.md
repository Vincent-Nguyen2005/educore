# Requirements Traceability Matrix

**Rà soát 28/11/2026.** `Baseline` = code Python hiện hữu có phần chức năng, **không** chứng minh đạt yêu cầu đích. `Pending` = chưa có implementation/test đủ điều kiện. Đường dẫn tương đối từ file này. Test result chỉ ghi `PASS (07/11/2026)` khi đã có bằng chứng trong báo cáo hiện hữu; các kiểm tra khác là `Not Tested`.

| ID | Requirement description | Quality attribute | Component | ADR | Implementation file | Test case | Test result / evidence | Status |
|---|---|---|---|---|---|---|---|---|
| REQ-01 | 2 tenant độc lập và dữ liệu mẫu | Security | tenant DB | [ADR-001](../../adr/001-tenancy.md) | [init](../../src/core/init/01-tenants.sh) | [integration](../../tests/integration.py) | PASS (07/11/2026), [verification](../11-verification.md) | Baseline |
| REQ-02 | Onboard tenant, subdomain, active, quota ≤24h | Operability | control plane | [ADR-002](../../adr/002-tenant-identity.md) | — | — | Not Tested | Pending |
| REQ-03 | JWT login/logout, host/claim/membership khớp | Security | auth + tenant resolver | [ADR-002](../../adr/002-tenant-identity.md) | [demo auth](../../src/core/app.py) | — | Not Tested; demo key không phải JWT | Pending |
| REQ-04 | RBAC, quản trị tenant, super admin | Security | authorization | [ADR-002](../../adr/002-tenant-identity.md) | — | — | Not Tested | Pending |
| REQ-05 | Student/lecturer/course/class/semester/enrollment | Correctness | academic module | — | — | — | Not Tested | Pending |
| REQ-06 | Exam/question/schedule/attempt/time limit | Correctness | exam module | [ADR-005](../../adr/005-exam-receipt.md) | [demo UI](../../src/core/static/exam-demo.html) | — | Not Tested | Pending |
| REQ-07 | Autosave, offline buffer, restore | Reliability | exam client + API | [ADR-005](../../adr/005-exam-receipt.md) | [API](../../src/core/app.py), [UI](../../src/core/static/exam-demo.html) | [integration](../../tests/integration.py), [restart](../../tests/restart.py) | PASS một nháp offline, giới hạn ở [verification](../11-verification.md) | Baseline |
| REQ-08 | Async submission, receipt durable, status, idempotency | Reliability | API + worker | [ADR-005](../../adr/005-exam-receipt.md) | [API](../../src/core/app.py), [worker](../../src/core/worker.py) | [integration](../../tests/integration.py) | PASS baseline DB receipt; không có RabbitMQ/outbox | Baseline |
| REQ-09 | Queue broker durable, publisher confirm, retry/DLQ | Reliability | outbox + RabbitMQ + worker | [ADR-005](../../adr/005-exam-receipt.md) | — | — | Not Tested | Pending |
| REQ-10 | Công thức theo tenant 10/30/60 và 20/20/60 | Correctness | grading | [ADR-004](../../adr/004-grading.md) | [grade](../../src/core/grading.py), [seed](../../src/core/init/01-tenants.sh) | [unit](../../tests/test_grading.py) | PASS trong [verification](../11-verification.md) | Baseline |
| REQ-11 | Version, publish, rollback, lịch sử điểm | Correctness | grading | [ADR-004](../../adr/004-grading.md) | [schema](../../src/core/init/schema.sql) | — | Not Tested; chỉ có version trong schema | Pending |
| REQ-12 | Plugin registry, manifest, approval, lifecycle | Extensibility | plugin manager | [ADR-003](../../adr/003-plugin.md) | [QR toggle](../../src/core/app.py) | [integration](../../tests/integration.py) | PASS bật/tắt QR; chưa cài/gỡ/approve | Baseline |
| REQ-13 | Grading, post-submission, widget extension points | Extensibility | plugin contracts | [ADR-003](../../adr/003-plugin.md) | — | — | Not Tested | Pending |
| REQ-14 | Plugin ngoài tiến trình, timeout/fault isolation | Availability | QR process | [ADR-003](../../adr/003-plugin.md) | [plugin](../../src/plugin-qr/app.py), [caller](../../src/core/app.py) | — | Not Tested fault matrix | Baseline |
| REQ-15 | PostgreSQL RLS FORCE + tenant_id + app role tối thiểu | Security | database | [ADR-001](../../adr/001-tenancy.md) | [SQL tham chiếu, chưa chạy](../../database/policies/shared-schema-reference.sql) | — | Not Tested; baseline DB riêng, **không có RLS** | Pending |
| REQ-16 | Thiếu WHERE vẫn không đọc/sửa/xóa chéo tenant | Security | database + policy | [ADR-001](../../adr/001-tenancy.md) | [DB role](../../src/core/init/01-tenants.sh) | [integration](../../tests/integration.py) | PASS chỉ cho cross-DB role; chưa test RLS | Pending |
| REQ-17 | Tenant-aware cache/queue/log/background | Security | infrastructure | — | [worker baseline](../../src/core/worker.py) | — | Not Tested | Pending |
| REQ-18 | Noisy neighbor, quota, pre-scale | Performance | gateway/worker | — | — | — | Not Tested | Pending |
| REQ-19 | 8K nộp/60s, p95 <2s, 0 mất/trùng | Performance | submission path | [ADR-005](../../adr/005-exam-receipt.md) | [load script](../../src/loadtest/load.py) | [raw](../../results/load-8000-60s-async.json) | 8K/60s, p95 266.65ms local 07/11; chưa chứng minh target production | Baseline |
| REQ-20 | Burst ngắn, spike/stress/soak, noisy neighbor | Performance | load test | — | — | — | Not Tested | Pending |
| REQ-21 | Restart API/worker/broker, RPO/RTO | Reliability | recovery | [ADR-005](../../adr/005-exam-receipt.md) | [restart test](../../tests/restart.py) | [verification](../11-verification.md) | API restart PASS; worker/broker chưa test | Baseline |
| REQ-22 | React/TypeScript responsive dashboard/admin pages | Usability | frontend | — | [demo HTML](../../src/core/static/exam-demo.html) | — | Not Tested; chưa có React | Pending |
| REQ-23 | ASP.NET Core/EF Core API, OpenAPI | Maintainability | backend | [ADR-006](../../adr/006-style.md) | [Flask baseline](../../src/core/app.py) | — | Not Tested; chưa có .NET API | Pending |
| REQ-24 | Docker Compose đủ 7 service, health/persistence/secrets | Deployability | deployment | — | [compose baseline](../../compose.yaml) | — | Not Tested cho stack mới | Pending |
| REQ-25 | STRIDE, audit, metrics, health/readiness | Security/Operability | monitoring | — | [health baseline](../../src/core/app.py) | — | Not Tested | Pending |
| REQ-26 | 5 QA scenario, ADR, diagram, báo cáo 32 mục | Documentation | docs | [ADR index](../../adr/README.md) | [SAD](../10-sad.md) | peer review | Not Tested; cần đối chiếu phiên bản mới | Pending |
| REQ-27 | ≥2 phỏng vấn thật, không bịa kết quả | Validity | requirements | — | [template](../interviews/interview-template.md) | xác nhận người tham gia | Pending | Pending |
| REQ-28 | 30 câu bảo vệ gắn ADR/code/test | Explainability | presentation | [ADR index](../../adr/README.md) | [10 câu baseline](../12-presentation.md) | review nhóm | Not Tested | Pending |

## Quy tắc cập nhật

### Bằng chứng bổ sung Phase 2 — 02/12/2026

Bảng chính ở trên ghi baseline tại 28/11/2026. Phần triển khai mới được đối chiếu dưới đây; các yêu cầu rộng hơn vẫn giữ trạng thái chưa hoàn thành nếu thiếu module hoặc acceptance test.

| ID | Phạm vi đã triển khai | Bằng chứng | Trạng thái yêu cầu đầy đủ |
|---|---|---|---|
| REQ-03/04 | JWT login, tenant claim/host match, TenantAdmin/Registrar bảo vệ API | `src/EduCore.Api/Program.cs`, `TenantResolutionMiddleware.cs`; `tests/integration-dotnet.ps1` PASS 401/403 | In Progress: refresh/logout, membership quản trị và vai trò khác chưa có |
| REQ-05 | CRUD sinh viên, học phần, giảng viên, học kỳ | `src/EduCore.Api/Program.cs`, `AcademicEndpoints.cs`, `frontend/src/`; HTTP integration qua web proxy PASS | In Progress: lớp và ghi danh chưa có |
| REQ-15/16 | Shared schema FORCE RLS, role `educore_app` không BYPASSRLS cho năm bảng; cross-tenant SELECT/INSERT/UPDATE/DELETE | `database/migrations/001_dotnet_shared_schema.sql`, `002_academic_catalog.sql`, `database/tests/rls-dotnet.sql`; SQL RLS PASS, HTTP integration PASS | In Progress: các bảng nghiệp vụ tương lai cần chính sách riêng |
| REQ-22 | React/TypeScript login, dashboard, CRUD bốn loại dữ liệu qua API | `frontend/src/`, `npm.cmd run build` PASS, web Docker HTTP 200 | In Progress: chưa đủ module |
| REQ-23 | ASP.NET Core 10, EF Core/PostgreSQL, OpenAPI, health | `EduCore.slnx`, `dotnet build EduCore.slnx --no-restore` PASS 0 warning; xUnit 4/4 PASS | Done cho backend foundation; hệ thống tổng thể In Progress |
| REQ-24 | Docker PostgreSQL/API/web trong stack mới | `compose.dotnet.yaml`, `scripts/start-dotnet-stack.ps1`; ba container chạy, API test qua proxy PASS | In Progress: RabbitMQ/Redis/worker stack mới Pending |

Khi đóng một hàng, thay `—` bằng file thật, tên test và raw evidence; ghi môi trường/ngày trong test report. Nếu ADR thay đổi, cập nhật cả mã, diagram và ma trận trong cùng thay đổi. Không nâng `Baseline` lên `Done` chỉ nhờ tài liệu thiết kế.

### Bằng chứng Phase 3 — 04/12/2026

| ID | Phạm vi .NET mới | Bằng chứng thực tế | Trạng thái đầy đủ |
|---|---|---|---|
| REQ-06/08/09 | Exam, question, attempt, Student auth, durable submission receipt/outbox, RabbitMQ publisher/worker, Redis cache | `database/migrations/003_exam_submission.sql`; `tests/integration-exam-dotnet.ps1` PASS thường và khi broker dừng | In Progress: chưa đạt 8K/60s; chưa kiểm tra restart API/worker, client autosave |
| REQ-15/16 | FORCE RLS và bốn policy trên 11 bảng, composite FK tenant cho bảng thi | `tests/EduCore.RlsTests/Program.cs` 17 assertions PASS bằng `educore_app`; HTTP JWT CRUD PASS | In Progress: membership revocation, pool dưới tải |
| REQ-17 | Queue message mang tenant, worker kiểm tra tenant catalog/receipt; Redis key có tenant prefix | `src/EduCore.Api/SubmissionMessaging.cs`, `RedisExamCache.cs`; E2E PASS | In Progress: cache/queue isolation test A/B độc lập chưa đủ |

### Bằng chứng Phase 3 Part 2 — 04/12/2026

Các hàng baseline ở bảng đầu ghi trạng thái tại 28/11; bảng này là trạng thái triển khai mới nhất.

| ID | Phạm vi đã kiểm chứng | Bằng chứng | Trạng thái yêu cầu đầy đủ |
|---|---|---|---|
| REQ-02 | Tenant C runtime, admin, công thức, active sau kiểm tra isolation, lặp lại an toàn; 18,68s | [CLI](../../src/EduCore.Provisioning/Program.cs), [integration](../../tests/integration-provisioning-dotnet.ps1) PASS | In Progress: quota, DNS, plugin và fault injection chưa có |
| REQ-06/07/08/09 | Exam/attempt, autosave revision, receipt/outbox atomic, publisher confirm, worker và DLQ | [exam test](../../tests/integration-exam-dotnet.ps1) PASS thường, broker/worker outage và API restart; RTO 9,29s | In Progress: offline browser, crash giữa commit/ACK chưa thử |
| REQ-10/11 | Công thức tenant A/B, validation, publish/rollback, audit, grade snapshot | [grading test](../../tests/integration-grading-dotnet.ps1) PASS; [unit](../../tests/EduCore.UnitTests/GradingTests.cs) PASS | Done cho grading cơ bản; plugin grading extension Pending |
| REQ-15/16 | FORCE RLS bốn policy trên 14 bảng tenant; app role không BYPASSRLS; FK ghép tenant | [RLS runner](../../tests/EduCore.RlsTests/Program.cs) 19 assertions PASS; [HTTP test](../../tests/integration-dotnet.ps1) PASS | In Progress: membership revocation và pool dưới tải |
| REQ-17 | Tenant prefix Redis, tenant/receipt lookup trong worker | [cache](../../src/EduCore.Api/RedisExamCache.cs), [worker](../../src/EduCore.Api/SubmissionMessaging.cs) | In Progress: fault isolation và A/B cache collision chưa đủ |
| REQ-18/19/20 | 8K/60s load và burst, reconcile PostgreSQL | [raw 8K/60](../../results/qa01-dotnet-8000-60-31a5079f83d1.json), [report](../phase3-part2-report.md) | **Fail QA-01**: elapsed 80,77s, p95 2.737ms; burst fail; noisy neighbor Pending |
| REQ-21 | API restart, broker/worker stop/start | [exam test](../../tests/integration-exam-dotnet.ps1) PASS; API RTO 9,29s | In Progress: worker crash commit/ACK, browser offline RPO Pending |
| REQ-24 | Local API/web/DB/RabbitMQ/Redis/worker containers | [compose](../../compose.dotnet.yaml), [startup](../../scripts/start-dotnet-stack.ps1) PASS | In Progress: plugin service của .NET Pending |

### Bằng chứng Phase 4 Part 2 — 04/12/2026

| ID | Phạm vi đã kiểm chứng | Bằng chứng | Trạng thái yêu cầu đầy đủ |
|---|---|---|---|
| REQ-18/19/20 | Giới hạn đồng thời theo tenant, benchmark A/B và 8K load | [report](../phase4-part2-report.md), [harness](../../tests/benchmark-noisy-neighbor.ps1), [8K/55s](../../results/qa01-dotnet-8000-55-4e408352d5eb.json), [8K/5s](../../results/qa01-dotnet-8000-5-f67200b635b3.json) | **Fail**: burst 4.435/8.000 ACK, 4 commit không được client thấy ACK; A p95 vẫn ~30× standalone khi B tải |
| REQ-21 | Browser process close/reopen, crash worker trước commit và sau commit/trước ACK | [browser](../../results/qa02-browser-close-reopen-20261204-190608.json), [before](../../results/qa02-worker-beforecommit-20261204-191222.json), [after](../../results/qa02-worker-aftercommitbeforeack-20261204-191302.json) | In Progress: shell/draft sống qua offline reopen nhưng UI thi cần online reauthentication; hai checkpoint worker PASS 1 submission/1 receipt |
| REQ-15/16 | RLS và JWT/CRUD regression sau giới hạn tài nguyên | [RLS](../../tests/run-rls-dotnet.ps1) 19 assertions, [HTTP](../../tests/integration-dotnet.ps1) PASS | In Progress: loaded pool, membership revocation, plugin/backup isolation |

### Phase 4 Part 2 plugin evidence, 04/12/2026

| Requirement | Implemented and tested | Remaining |
|---|---|---|
| REQ-15/16, QA-03 | Migration 008 applies FORCE RLS to tenant plugin installations, deliveries and audit. [RLS runner](../../tests/EduCore.RlsTests/Program.cs) passed 23 assertions across 17 tenant tables, including 100 interleaved A/B requests on a pool of two connections. | Membership revocation and selective restore isolation. |
| QA-04 plugin lifecycle | [Lifecycle test](../../tests/integration-plugin-dotnet.ps1) passed A install/enable, one notification, disable, B isolation and uninstall without core restart. [Outage test](../../tests/integration-plugin-outage-dotnet.ps1) passed core processing during plugin outage, retry, restart and exactly one journal event. | Grading/dashboard extension points, invalid manifest and version compatibility tests. |
