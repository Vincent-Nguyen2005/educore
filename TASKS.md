# Công việc EduCore

Quy ước: `[x]` có file hoặc bằng chứng hiện hữu; `[ ]` chưa hoàn tất. `Baseline` nghĩa là chức năng Python hiện có, không đồng nghĩa đạt prompt đích. Khi hoàn tất việc, ghi ngày, lệnh test, kết quả và evidence vào ma trận.

## Phase 1–4: phân tích và kiến trúc

- [x] Rà soát workspace, công cụ, baseline và khoảng trống (28/11/2026).
- [x] Tạo kế hoạch và ma trận truy vết bản đầu.
- [x] Tạo mẫu phỏng vấn; **chưa phỏng vấn người thật**.
- [x] Tạo bảng biến thiên 2 tenant mô phỏng; **chưa được trường xác nhận**.
- [ ] Nhóm xác nhận stakeholder, quy chế, ADR-001 và quyết định stack/tenancy đích.
- [x] QA-01..05 có response measure, acceptance criteria và phương pháp thử tại `docs/architecture/quality-attribute-scenarios.md`.
- [ ] Hoàn thiện threat model, capacity plan, ADR và view khớp triển khai mới.

## Phase 5–10: triển khai

- [x] Baseline: 2 tenant bằng 2 database/role, grade khác nhau, receipt idempotent, autosave, plugin QR ngoài tiến trình.
- [ ] Migration shared schema + tenant_id + FORCE RLS và app role tối thiểu, nếu ADR phê duyệt. SQL tham chiếu tại `database/policies/shared-schema-reference.sql` **chưa chạy**.
- [ ] JWT với issuer/audience/expiry/signature, subdomain/claim/membership nhất quán, RBAC.
- [ ] Tenant onboarding, active/inactive, quota, subdomain, tài khoản tenant.
- [ ] Student, lecturer, course, class, semester, enrollment CRUD có authorization.
- [ ] Exam/question/schedule/attempt và kiểm tra thời hạn.
- [ ] Formula version/rollback/publish và lịch sử kết quả.
- [ ] Registry manifest, approval, install/enable/disable/uninstall và 3 extension point.
- [ ] Receipt + transactional outbox, RabbitMQ publisher confirm, worker retry/DLQ.
- [ ] React/TypeScript dashboard và trang quản trị; autosave offline test.
- [ ] Docker Compose đầy đủ PostgreSQL/Redis/RabbitMQ/API/worker/plugin/frontend.

## Phase 11–14: chứng minh và bàn giao

- [x] Baseline có unit/integration/restart và raw load test ngày 07/11/2026, xem `docs/11-verification.md`.
- [ ] Test PostgreSQL RLS thực với query thiếu WHERE, context thiếu/sai, connection pool tái sử dụng.
- [ ] Cross-tenant read/update/delete, cache, queue, plugin permission và JWT-host mismatch.
- [ ] k6 8K/60s + burst 5s, noisy neighbor, stress/soak; đối chiếu receipt trong DB.
- [ ] Restart API, worker, broker trong lúc xử lý; ghi RPO/RTO thực.
- [ ] Báo cáo 32 mục, test report, ma trận traceability cập nhật, ≥30 câu bảo vệ.

## Nhật ký phase

| Phase | Ngày | File/kiểm tra | Kết quả | Việc còn lại |
|---|---|---|---|---|
| Rà soát | 28/11/2026 | `README.md`, `compose.yaml`, `src/core`, `docs`, `adr`, `tests`; `dotnet --version`, `node --version`, `docker --version` | Baseline Python và tài liệu hiện hữu; .NET 10.0.404, Node 24.19.0, Docker CLI 29.9.2; k6 CLI chưa có | Kiểm tra Docker engine, chọn kiến trúc đích, test thực |
| Kiểm chứng baseline | 28/11/2026 | VS Code task `EduCore Python unit tests`; `.venv/Scripts/python.exe tests/integration.py`; `docker compose ps` | 2/2 unit PASS; integration PASS (grading, cách ly hai DB, idempotency, autosave, QR); 4 container đang chạy, DB healthy | Chưa chạy RLS, worker/broker restart, k6, full stack đích |

## Phase 2 — trạng thái triển khai ngày 02/12/2026

Trạng thái dưới đây phản ánh **hệ thống .NET mới**. Các dòng baseline Python ở trên vẫn đúng cho prototype cũ nhưng không được xem là hoàn thành các module tương ứng của hệ thống mới.

| Hạng mục | Trạng thái | Bằng chứng và giới hạn |
|---|---|---|
| 2.1 Backend foundation | Done cho nền tảng | `EduCore.slnx`, `src/EduCore.Api`, `src/EduCore.Infrastructure`; `dotnet build EduCore.slnx --no-restore` PASS, 0 warning; 4/4 xUnit PASS. API có DI, EF Core/PostgreSQL, exception handler, OpenAPI, health check. |
| 2.2 Multi-tenancy | Done cho các bảng hiện có | `database/migrations/001_dotnet_shared_schema.sql` và `002_academic_catalog.sql` đã chạy trong database Docker mới; FORCE RLS và role `educore_app`; SQL RLS test PASS; HTTP cross-tenant SELECT/UPDATE/DELETE PASS. Chưa áp dụng cho module tương lai. |
| 2.3 JWT/RBAC | In Progress | Login JWT và role TenantAdmin/Registrar; test 401 token thiếu/sai, 403 tenant mismatch PASS. Chưa có refresh token, logout/revocation và đủ role theo yêu cầu. |
| 2.4 Business modules | In Progress | Sinh viên, học phần, giảng viên và học kỳ có CRUD, validation cơ bản, tenant isolation và HTTP integration test PASS. Lớp/ghi danh/thi cử .NET và các nghiệp vụ còn lại Pending. |
| 2.5 React frontend | In Progress | `frontend/` có login, dashboard, CRUD bốn loại dữ liệu qua API; `npm.cmd run build` PASS, trang login render trong browser. Chưa có màn hình cho module chưa triển khai. |
| 2.6 RabbitMQ & Redis | Pending | Chưa tích hợp vào hệ thống .NET. |
| 2.7 Docker integration | In Progress | PostgreSQL mới healthy, API/web image build và container chạy; `scripts/start-dotnet-stack.ps1` PASS, web trả HTTP 200, kiểm thử API qua web proxy PASS. RabbitMQ/Redis/worker của stack .NET Pending. |
| 2.8 QA | In Progress | xUnit 4/4 PASS, integration HTTP qua web proxy PASS cho bốn bảng, SQL RLS PASS; chưa có E2E browser sau đăng nhập, load test và 5 quality scenario cho stack mới. |
| 2.9 Architecture docs | In Progress | README và TASKS cập nhật; C4/AWS/ERD/matrix/ADR cho implementation mới vẫn cần đồng bộ. |

## Phase 3 — kiểm chứng ngày 04/12/2026

| Hạng mục | Trạng thái | Bằng chứng và việc còn lại |
|---|---|---|
| ADR multi-tenancy | In Progress | `adr/008-tenancy-decision-matrix.md` so sánh 4 phương án bằng ma trận có trọng số. Vẫn Proposed; cần stakeholder chấp thuận và số đo tải/restore. |
| QA-03 tenant isolation | In Progress | `tests/EduCore.RlsTests` PASS 15 assertions trên PostgreSQL thật bằng `educore_app`: 5 bảng FORCE RLS, SELECT/UPDATE/DELETE raw SQL, INSERT/UPDATE sai tenant, context thiếu/sai, A/B đồng thời, cùng physical connection dùng lại. `tests/integration-dotnet.ps1` PASS JWT và cross-tenant CRUD. Chưa có membership revocation, FK ghép tenant, test tải connection pool và bảng nghiệp vụ tương lai. |
| QA-01 submission burst | Pending | Stack .NET chưa có exam/attempt/receipt/outbox/RabbitMQ worker; không có kết quả k6 8K/60s cho .NET. |
| QA-02 restart recovery | Pending | Chưa có exam autosave/IndexedDB hoặc đo RPO/RTO cho .NET. |
| QA-04 grading/plugins | Pending | Chưa có .NET grading/version/plugin contract. |
| QA-05 tenant onboarding | Pending | Tenant catalog .NET vẫn lấy từ cấu hình tĩnh. |

Lệnh đã chạy: `dotnet build tests/EduCore.RlsTests/EduCore.RlsTests.csproj` PASS 0 warnings/errors; `dotnet test EduCore.slnx --no-restore` PASS 4/4; `powershell -NoProfile -ExecutionPolicy Bypass -File tests/run-rls-dotnet.ps1` PASS 15 assertions; `powershell -NoProfile -ExecutionPolicy Bypass -File tests/integration-dotnet.ps1` PASS. Docker Desktop được khởi động, `net-db`, `net-api`, `net-web` đang chạy. Không đánh dấu bất kỳ quality scenario nào Done.

## Phase 3 Part 2 — kết quả mới nhất 04/12/2026

| Hạng mục | Trạng thái | Bằng chứng / thiếu sót |
|---|---|---|
| ADR multi-tenancy | In Progress | ADR-008 giữ Proposed; shared schema và database-per-tenant cùng 365/500. .NET tiếp tục kiểm chứng shared schema, Python vẫn baseline riêng. |
| QA-01 | **Fail** | Receipt/outbox atomic, RabbitMQ confirm/quorum/DLQ, worker idempotent, Redis tenant cache; E2E broker outage PASS. Load 8K/60: 8.000/8.000 202, 0 mất/trùng, nhưng 80,77s thực tế, p95 2,74s; burst thực 5s không đạt. Xem `docs/phase3-part2-report.md`. |
| QA-02 | In Progress | Autosave server theo revision, React localStorage và retry cùng key; API restart test RTO 9,29s và khôi phục đáp án PASS; worker/broker outage PASS. Chưa có browser offline E2E, restart đúng thời điểm commit/ack hay RPO đo đầy đủ. |
| QA-03 | In Progress | RLS test 19 assertions trên 14 bảng, composite FK, raw SQL và pool; HTTP tenant isolation PASS. Chưa có membership revocation và pool dưới tải. |
| QA-04 | In Progress | Grading A=8,2/B=8,3, validation, version/publish/rollback, audit và snapshot điểm PASS; plugin architecture thực sự Pending. |
| QA-05 | In Progress | CLI tạo Tenant C 18,68s, catalog cập nhật runtime, login/cách ly A-C/idempotent rerun PASS. Plugin default/failure injection/DNS và thời gian nghiệp vụ 24h Pending. |
| Migration/backup/noisy neighbor | In Progress | Migration 003–006 áp dụng local PASS; restore theo tenant, 50 tenant và noisy-neighbor benchmark Pending. |

Kiểm tra cuối 04/12: `dotnet build EduCore.slnx --no-restore` PASS 0 warnings/errors; `dotnet test EduCore.slnx --no-restore` PASS 6/6; `npm.cmd run build` PASS; migration runner chạy lại PASS; RLS 19/19; integration JWT/CRUD, exam, grading, Tenant C đều PASS. Kết quả tải và giới hạn ở [báo cáo](docs/phase3-part2-report.md). Không commit/push trong đợt này.

## Phase 4 — kết quả tiếp tục 04/12/2026

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| QA-01 | **Fail / In Progress** | Ba lần 8K lịch 55s: 8.000 ACK trước 60s, p95 1,45–1,75s, 0 mất/trùng. Spike 8K/5s thất bại: 3.303 ACK, 4.697 lỗi client, p95 20,13s. Xem `docs/phase4-report.md` và `results/qa01-dotnet-*.json`. |
| QA-02 | **In Progress** | Browser offline reload PASS; local revision 2 khôi phục, reconnect đồng bộ revision 2, nộp và PostgreSQL xác nhận 1 submission/1 receipt; cache không có API; đổi account/tenant không thấy bản nháp A; deadline server HTTP 409. Chưa thử đóng/mở lại toàn bộ browser, crash commit/ACK, đo RPO đầy đủ. |
| QA-03 | In Progress | Regression 19 RLS assertions và JWT/CRUD A/B PASS. Membership revocation và pool dưới tải chưa kiểm chứng. |
| QA-04 | In Progress | Grading từ Phase 3 giữ nguyên; plugin .NET thực sự chưa triển khai. |
| QA-05 | In Progress | Tenant C từ Phase 3 giữ nguyên; plugin defaults/failure injection chưa làm. |
| Backup/restore | Pending | Chưa có bài thử tenant-selective restore. |
| Noisy neighbor | **Fail / In Progress** | A riêng p95 109,30ms; A đồng thời B 2.000/10s p95 11.657,43ms, chỉ 65/100 ACK trong 10s. 0 receipt mất/trùng. Cần giới hạn tải công bằng và đo lại; xem `docs/phase4-report.md`. |

Regression sau sửa offline: `dotnet build EduCore.slnx --no-restore` PASS 0 warning/error; `npm.cmd run build` PASS; `dotnet test EduCore.slnx --no-restore` 6/6 PASS; exam integration PASS; JWT/CRUD integration PASS; RLS 19/19 PASS. Docker net-db, net-api, net-web, net-rabbit, net-redis, net-publisher, net-worker đang chạy. Không commit/push.

## Phase 4 Part 2 — tiếp tục ngày 04/12/2026

| Task | Trạng thái | Bằng chứng và điểm tiếp tục |
|---|---|---|
| Noisy Neighbor | **Fail / In Progress** | Benchmark A 100/10s + B 2.000/10s có chung mốc UTC. A p95 giảm từ 11.328ms xuống 1.643ms với cổng đồng thời theo tenant, B 2.000/2.000 ACK, 0 mất/trùng. A riêng p95 55ms nên mức suy giảm vẫn ~30 lần, không đạt mục tiêu đề xuất 2×. Xem `docs/phase4-part2-report.md`. Cần đo thread pool, DB/queue theo thời gian và thử cô lập tài nguyên sâu hơn. |
| QA-01 burst | **Fail / In Progress** | 8K/55s: 8.000 ACK trước 60s, p95 503ms, 0 mất/trùng. 8K/5s: 4.435 ACK, 3.565 lỗi client, 4 commit không có client ACK, 0 trùng; raw JSON được giữ. Chưa đạt burst, cần capacity/scaling và retry/status lookup cho ACK mơ hồ. |
| QA-02 close/reopen | **In Progress** | Playwright persistent Edge đóng toàn bộ process rồi mở lại offline: shell và draft còn; UI thi không mở trước khi xác thực lại online. Sau login khôi phục đáp án, PostgreSQL 1 submission/1 receipt. Cần thiết kế offline authentication không làm lộ dữ liệu trên thiết bị dùng chung trước khi coi PASS. |
| QA-02 worker crash | Done cho 2 checkpoint đã thử | FaultTest-only injection trước commit: rollback rồi xử lý lại, recovery 7,01s; sau commit/trước ACK: redelivery idempotent, recovery 2,69s. Mỗi case 1 submission/1 receipt. Các failure scenario khác và RPO/RTO toàn hệ thống vẫn In Progress. |
| QA-03 regression | In Progress | 23 RLS assertions trên 17 bảng, 100 yêu cầu A/B xen kẽ qua pool hai kết nối, JWT/CRUD và grading integration PASS. Membership revocation, Redis/queue/restore isolation còn Pending. |
| Plugin .NET / QA-04 | In Progress | Registry + FORCE RLS, manifest allowlist, operator approve/revoke, .NET notification process, tenant lifecycle, HMAC, retry và outage recovery PASS; xem `results/qa04-plugin-20261204-194041.json` và `results/qa04-plugin-outage-20261204-204434.json`. Grading/dashboard extension, invalid manifest và compatibility integration Pending. |
| QA-05, tenant backup/restore, migration 50 tenant | Pending | Chưa kiểm chứng thêm trong đợt này. Không thay đổi ADR Proposed. |

Lệnh đã chạy: `dotnet build EduCore.slnx --no-restore`, `dotnet test EduCore.slnx --no-restore`, `npm.cmd run build`, `scripts/start-dotnet-stack.ps1`, `tests/benchmark-noisy-neighbor.ps1`, `tests/run-load-dotnet.ps1` (8K/55s và 8K/5s), `tests/run-browser-close-reopen.ps1`, `tests/integration-worker-fault-dotnet.ps1` ở cả hai checkpoint, `tests/integration-exam-dotnet.ps1`, `tests/integration-dotnet.ps1`, `tests/integration-grading-dotnet.ps1`, `tests/run-rls-dotnet.ps1`. Chi tiết và raw evidence: `docs/phase4-part2-report.md`. Chưa commit/push.

## Kiểm chứng và dashboard admin ngày 05/12/2026

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| Trang dữ liệu admin | **Done (local)** | API tenant-scoped, TenantAdmin only; React tự cập nhật mỗi 5s. Integration A tăng 1/B giữ nguyên, cross-tenant 403, anonymous 401; headless Edge tự thấy số mới. Xem `docs/verification-2026-12-05.md`. |
| QA-01 burst / pre-scaling | **Fail / In Progress** | Không có thay đổi capacity hoặc pre-scaling; giữ nguyên kết quả 8K/5s Fail. Không gắn nhãn Pass từ kết quả 8K/55s. |
| QA-02 offline 60s và quota | **In Progress** | Browser offline 60s + reload + quota `localStorage` PASS cho nhánh đã thử; UI không báo lưu thành công khi quota error; 1 submission/1 receipt. Đóng/mở toàn process kiểm tra lại: shell/draft còn nhưng UI thi cần login online; IndexedDB, RPO/RTO tổng thể chưa đạt đủ. |
| QA-03 A/B isolation | **In Progress** | RLS 23 assertions PASS, grading A/B PASS, dashboard student/cross-tenant bị chặn. Membership revocation và backup/cache/queue isolation còn thiếu. |
| QA-04 plugin | **In Progress** | Notification lifecycle A/B và không redeploy core PASS; grading/dashboard plugin extensions và invalid manifest còn thiếu. |
| QA-05 onboarding | **In Progress** | Tenant C login/cách ly/idempotent retry PASS; DNS, plugin defaults, fault injection, 50 tenant còn thiếu. |
| Slide | **Done (corrected copy)** | Bản gốc giữ nguyên; PPTX/PDF hiệu chỉnh trong `deliverables/`, PowerPoint mở được 18 slide. Peer review từ nhóm độc lập vẫn Pending. |

## Demo thử tải trực quan ngày 05/12/2026

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| Panel QA-01 trên trang admin | **Done (local)** | Polling số liệu tiến độ mỗi giây từ tệp kết quả chỉ đọc; TenantAdmin only, A/B 403, anonymous 401; headless Edge đã hiển thị run `27b9428742f2`. Xem `docs/admin-live-load-demo-2026-12-05.md`. |
| QA-01 8.000/5s | **Fail** | Run `27b9428742f2`: 3.320 request bắt đầu/5s, 128 ACK/5s, 4.243 ACK cuối lượt, 3.757 lỗi, p95 25.034,63ms, 12 commit không có ACK phía client, 0 mất receipt đã ACK/0 trùng. Test runner exit 0 chỉ là hoàn tất đo; không phải scenario PASS. |
| Slide và DOCX | **Done cho bản cập nhật nội dung** | `deliverables/EduCore_Slide_2026-12-05.pptx` và `deliverables/EduCore_Giai_phap_bai_toan_2026-12-05.docx` phản ánh mã dashboard và số liệu run mới. PowerPoint xuất PDF 19 slide, trang 18 có ảnh panel admin thật; trang 16–18 không tràn chữ. Word mở lại DOCX thành công, 5 trang/1.955 từ. |

## Admin web, audit và tối ưu burst — 05/12/2026

Branch `feat/admin-audit-and-burst`. Số liệu chi tiết: `docs/perf-log.md`.

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| A. `/api/me`, header tài khoản, đăng xuất, xử lý 401/hết hạn | **Done (local)** | `tests/integration-admin-audit-dotnet.ps1` 21 assertion PASS (anonymous 401, Student 403, A chỉ thấy A, token A + header B 403); browser test thấy header, badge tenant, đếm ngược token. |
| A. `admin_audit_log` FORCE RLS + trang nhật ký | **Done (local)** | Migration 009, chỉ cho ghi thêm với `educore_app`; ghi audit cho login, CRUD sinh viên, công thức điểm (version cũ/mới, rollback), plugin; trang tự làm mới mỗi 5s; toast `Đã lưu • nhật ký #id`. RLS 28 assertion trên 18 bảng PASS. Browser test: dòng audit xuất hiện sau khoảng 5,5s. |
| A. Công thức điểm / plugin / nút cách ly trên web | **Done (local)** | "Tính thử" A = 8,2 (browser test); B = 8,3 (integration grading); cài/bật/tắt/gỡ plugin qua UI; nút cách ly ra 403 → ĐẠT. |
| B. Metric hot path | **Done** | `SUBMIT_METRICS`/`OUTBOX_METRICS` mỗi giây, docker stats, `pg_stat_statements`. |
| QA-01 8.000/5s | **Fail / In Progress** | Baseline 1.316 ACK trong 5s, p95 1.022 ms → tốt nhất 7.410 ACK trong 5s, p95 470 ms; lượt lặp lại 6.582, p95 1.012 ms. 8.000/8.000 ACK, 0 mất/trùng/không ACK ở mọi lượt. Nút thắt còn lại: CPU PostgreSQL trên host 12 luồng dùng chung. |
| QA-01 8.000/55s | **Pass (local)** | Run `1b8207c3ecb0`: p95 12,4 ms, 8.000 ACK trước 60s. |
| C4 autosave write-behind Redis | **Done (local)** | `tests/integration-autosave-redis-dotnet.ps1` PASS, gồm cả cách ly key A/B. |
| C5 ACK mơ hồ | **Done (local)** | `GET /api/receipts/by-key/{key}`, retry cùng key trong `StudentExam.tsx`, đối chiếu by-key trong load test (`persistedNotTraceableByKey` = 0). Chưa có browser test cho nhánh mất mạng giữa lúc submit. |
| D. Noisy neighbor | **Fail / In Progress** | Quota tenant + trần chung; A p95 4,8× → 2,4× (FAIL) rồi 0,7× (ĐẠT) ở lượt lặp; chưa ổn định. |
| PgBouncer | Not done | Đã cân nhắc; pool không phải nút thắt theo số đo. Tenant context dùng `set_config(..., true)` (tương đương SET LOCAL) nên vẫn tương thích. |

## Đợt P0–P5 — 06/12/2026 (branch `feat/admin-audit-and-burst`)

Chỉ ghi số đo thật; file bằng chứng nằm trong `results/`. Hạng mục chưa đạt ghi rõ **Chưa** / **Một phần**.

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| P0 dữ liệu demo sạch | **Đạt (local)** | `scripts/reset-demo-data.ps1` (idempotent): mỗi trường HK1 2026–2027, 3 học phần, 3 giảng viên, 2 lớp học phần, 30 sinh viên tên Việt, 1 bài thi mở 10 câu MCQ, 1 bài thi đã đóng 18/20 bài có điểm. Công thức v1: A 20/30/50 → 8,2; B: 10/40/50 cho 8,1 nên đổi sang **10/30/60 → 8,3** (P2 chuyển sang biểu thức tương đương). Dữ liệu tải ở tenant `loadtest`/`loadtest2`. Browser test so khớp thẻ dashboard với seed; ảnh `results/screenshots/01..08`. |
| P1 lớp, ghi danh, tài liệu, bài thi, bài tập, đạo văn, bảng điểm, cảnh báo | **Đạt (local)** | Migration 012/013 FORCE RLS; `tests/integration-learning-dotnet.ps1` 73 assertion PASS (401/403, A không đọc/ghi B, file A không tải được từ B, 413, chấm tự động qua worker, plagiarism mock 5xx → retry → DLQ, nộp bài vẫn 201 khi mock tắt, CSV bảng điểm có version công thức). Browser `learning-flow.mjs`: tạo bài thi → SV làm → chấm 1/1 → bảng điểm. Ảnh 09–14. |
| P2.1 công thức biểu thức an toàn | **Đạt (local)** | Parser tự viết (không eval), whitelist CC/GK/CK, + - * / ( ), so sánh, ?:, min/max/round; validate khi lưu (lưới mẫu 0–10, chia 0); version/rollback; "Tính thử" bản nháp. A `0.2*CC + 0.3*GK + 0.5*CK` = 8,2; B `CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK` = 8,3. 22 unit test. |
| P2.2 plugin điểm danh QR nạp động | **Đạt (local)** | Manifest (id, semver, extension point, permissions, endpoint) đăng ký runtime bằng `scripts/register-plugin.ps1`, manifest xấu bị từ chối (exit ≠ 0); plugin là container riêng gọi qua HTTP timeout 3 s; QR 60 s ký HMAC theo tenant; check-in đổ vào tỷ lệ vắng của cảnh báo. Plugin treo (docker pause): mở phiên 504 sau 3.028 ms, nộp bài 202 trong 133 ms. B không thấy plugin chỉ cài cho A; QR của A bị B từ chối. |
| P2.3 SSO OIDC giả lập | **Đạt (local)** | `mock-idp` RS256, issuer/client riêng từng trường; nút "Đăng nhập bằng tài khoản trường"; map theo email + membership; token IdP-A vào B → 401 (kể cả email tồn tại ở cả hai trường); nonce sai, chữ ký sửa, email lạ → 401. `tests/integration-p2-dotnet.ps1` 53 assertion PASS; browser `p2-flow.mjs`, ảnh 15–21. |
| P3 autosave client | **Đạt (local)** | Sửa lỗi: interval đồng bộ 5 s bị tạo lại sau mỗi câu trả lời nên SV trả lời liên tục không bao giờ được đồng bộ. Browser `tests/run-browser-autosave-lag.ps1`: 30 câu/30 s, 0 lần thiếu bản lưu cục bộ, độ trễ server tối đa 4 s (`results/p3-autosave-lag-*.json`). |
| P3 restart API/worker/Redis | **Đạt (local)** | `tests/reliability-restart.ps1`: 200 SV ảo × 1 câu/s, restart API@30s, worker@60s, Redis@90s. 0 autosave đã ACK bị mất; công việc chỉ nằm trên thiết bị tối đa 14,02 s (gồm 1,5 s tạm dừng để đo); 200/200 biên nhận ACK + lưu + xử lý, 0 mất, 0 trùng; API phục hồi 4,65 s; worker/Redis restart không gây lỗi phía client. `results/reliability-20261206-124628-9a7433bddb20.json`. |
| Lỗi phát hiện khi làm P3 | **Đã sửa** | Tenant catalog refresh tạo connection string sai (Max Pool 5 < Min Pool 20) nên tenant mới provision sau khi API khởi động không bao giờ được nhận; lần chạy đầu thất bại vì lỗi này (`results/invalid-run-stale-tenant-catalog-*.json`). QA-02: sau P1, trang SV không tự mở lại lượt thi đang làm → đã sửa, `run-browser-close-reopen.ps1` PASS (1 submission/1 receipt). |
| P4 chi phí theo tenant | **Đạt (local)** | `tests/cost-per-tenant.ps1`: 2 → 12 tenant (10 tenant × 200 SV, provision bằng CLI thật, dọn sạch sau đo), tải nền 20 SV/tenant. Chi phí biên/tenant nhỏ: RAM ≈ 2,4 MiB, DB ≈ 0,05 MiB, 0 kết nối cố định, 0 migration thêm; p95 giữ 10,6 ms. Database-per-tenant: 1,69 MiB/kết nối rảnh, 8,58 MiB/database rỗng, 3,37 s migrate/database. Phân tích và ngưỡng tách tenant lớn (đề xuất, chưa phê duyệt) tại `docs/cost-model.md`; `results/cost-per-tenant-20261206-195453.json`. |
| P5 QA-01 8.000/5s lặp 3 lần | **Chưa đạt** | Tiêu chí giữ nguyên (8.000 ACK ≤ 5 s, p95 < 1 s, 0 mất/trùng). Generator giới hạn 4 CPU (BelowNormal): ACK ≤ 5 s trung vị 1.983 (988–2.271), chỉ khởi tạo được 3.651–4.984 request trong 5 s. Giới hạn 8 CPU: trung vị 2.944 (2.137–3.014), khởi tạo 4.668–5.014. Không giới hạn: trung vị **7.494** (6.779–7.957), p95 trung vị 289 ms (164–865 ms). 0/9 lượt đạt; mọi lượt 0 mất, 0 trùng. Khi bị giới hạn CPU, generator chạy chung host không tạo đủ tải, nên các lượt có giới hạn đo chủ yếu generator. Cần máy tải riêng để đo đúng. `results/p5-summary-20261206.json`. |
| P5 noisy neighbour lặp 3 lần | **Một phần** | Generator 4 CPU: p95 của A khi có B / A riêng = trung vị **2,03×** (1,06–3,24×); A riêng p95 14,9–31,3 ms, A có B 15,8–101,3 ms; B 2.000/2.000 ACK; 0 mất/trùng. Chưa ổn định dưới 2× ở mọi lượt. Loạt trước đó có lượt 3 thiếu file kết quả, đã ghi vào `results/p5-run1-mask0xF00.log`. |
| Kiểm chứng cuối 06/12 | **Đạt** | `dotnet build` 0 warning/0 error; `dotnet test` 22/22; `npm run build` PASS; `tests/run-integration-suite.ps1` 13/13 PASS (log `results/final-integration-suite-20261206.log`, từng test trong `results/final-suite-20261206/`); RLS 44 assertion / 27 bảng FORCE RLS; browser admin (thẻ khớp seed, 8,2 v1), learning, P2, close/reopen, autosave lag PASS; reset demo rồi đăng nhập TenantAdmin a và b thành công. Suite runner trước đó bỏ sót mọi test trừ worker-fault (lỗi vòng lặp PowerShell) — đã sửa trước lượt chạy được ghi nhận. |

## Đợt ADR-009 — burst 8.000/5 s đạt trung thực (06/12/2026)

Không tắt `synchronous_commit`, không bỏ request, không rút lịch gửi, giữ 8.000 bài và p95 < 1 s. Chi tiết và mọi lượt
chưa đạt: `docs/perf-log.md` mục E, `adr/009-burst-metric.md`.

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| Tiêu chí ĐẠT mới (ADR-009) | **Đạt** | Tiêu chí chính: started = 8.000, ACK = 8.000, p95 < 1 s, 0 mất, 0 trùng. "ACK trong 5 s" là chỉ số phụ, hiển thị ở panel load-demo, `run-load-dotnet.ps1`, `p5-repeat.ps1`, `burst-adr009.ps1`. Lý do: request cuối bắt đầu ở giây 4,999375 nên không thể ACK trước mốc 5 s. |
| Tính lại lượt cũ | **Đạt** | `tests/recompute-burst-criteria.ps1`. Trước đợt này: 1 đạt / 28 chưa đạt (2 file thiếu trường). Toàn bộ sau đợt: 12 đạt / 47 chưa đạt; tiêu chí cũ 0 / 59. |
| Bộ sinh tải vòng hở | **Đạt** | Phát đúng lịch, không giới hạn đồng thời phía client, độ trễ đo từ lúc phát; 8.000/8.000 phát trong lịch khi host đủ CPU (lệch lịch tối đa khoảng 24–27 ms). |
| Tạm dừng publisher/worker giờ cao điểm | **Đạt (local)** | `PeakGate`: bật khi có ≥ 500 lượt mở trên đề đóng trong 180 s, tối đa 300 s. Receipt vẫn commit trước 202. Riêng tính năng này: 2/6 lượt đạt, **không ổn định**. |
| Gom commit | **Đạt (local), giữ lại** | `SubmitBatcher`: cửa sổ 5 ms, tối đa 64 bài/transaction, kết quả riêng từng bài sau COMMIT, rollback thì chạy lại từng bài (idempotent). Riêng gom commit: 0/3. Lô tối đa 1: 0/3. Kết hợp với tạm dừng: CPU-giây DB trong burst −33 % (29,88 → 20,13), p95 2.085 → 58 ms. |
| QA-01 8.000/5 s, 2 API + 2 worker, đã làm nóng, 3 lượt | **Đạt (local)** | `results/burst-adr009-final-20261206-231739.json`: 3/3; p95 trung vị 58 ms (42–105); ACK tổng 8.000 mỗi lượt; ACK ≤ 5 s trung vị 7.975 (7.965–7.978); 0 mất, 0 trùng. Tổ hợp này đạt 9/9 lượt qua ba loạt. |
| Lượt xác nhận trên image cuối | **Đạt (local), chạy lại 08/12 23:24** | `results/burst-adr009-final-image-20261208-232459.json`: 3/3; p95 trung vị 96 ms (66–114); ACK 8.000 mỗi lượt; ACK ≤ 5 s trung vị 7.923 (7.823–7.947); DB 20,95 CPU-giây (20,86–22,34). Lần đo trước, ghi lại để đối chiếu: | Image có thêm bản sửa worker. Loạt chạy lúc 23:48 bị một ứng dụng khác trên host chiếm CPU (host 68 % khi stack rảnh): 0/3, file `results/invalid-host-contention-*`. Cần chạy lại khi host rảnh. |
| Hồi quy RLS / integration / reliability | **Đạt** | RLS 44 assertion; integration 13/13 (2 lần); unit 22/22; reliability-restart PASS sau khi sửa race của worker (lần 1: 198/200 xử lý). |
| Lỗi tìm thấy: worker reject message của tenant provision lúc runtime ngay sau khi restart | **Đã sửa** | Worker refresh catalog rồi requeue thay vì reject vào DLQ. |
| Chưa làm | **Chưa** | Đo cấu hình 1 API với hai thay đổi; đo trên host riêng cho DB và bộ sinh tải; kiểm chứng ngưỡng 500 lượt / 180 s với lịch thi thật. |

## Panel QA-01 với nhiều replica (09/12/2026)

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| Lưu tiến độ/kết quả lượt đo ở chỗ dùng chung | **Đạt (local)** | Migration 015 `load_test_runs`: FORCE RLS, 4 policy, không có DELETE; bộ sinh tải ghi bằng `educore_app` + tenant context; API đọc qua `TenantDbSession`. Bỏ file `qa01-progress-*.json` và mount `results/`. |
| Panel theo ADR-009 | **Đạt (local)** | Nhãn "Đạt (ADR-009)" / "Chưa đạt" lấy từ `verdict.passed`; lượt khác cỡ 8.000/5 s ghi kèm cỡ lượt; hiển thị chỉ số phụ ACK ≤ 5 s và số API instance. |
| Đếm đúng `apiInstances` | **Đạt (local)** | Header `X-EduCore-Instance`: 2 replica cho 2 (2.685/2.685); 1 replica cho 1. |
| Nguyên nhân gốc: nginx giữ IP cũ của API | **Đã sửa** | net-web proxy tới `net-publisher` (container đã nhận lại IP cũ của API); cả hai nginx giờ re-resolve DNS mỗi 5 s. |
| Reset demo giữ lượt đo | **Đạt (local)** | Reset xoá 509 + 514 dòng demo; 3 lượt của tenant a vẫn còn. |
| Test panel 8.000/5 s, 2 API | **Đạt (local)** | `tests/run-load-demo-panel.ps1`: lượt `04f29a9516a3` hiện đúng mã và nhãn sau 117 ms (giới hạn 5 s). |
| Hiệu năng các lượt kiểm chứng này | **Không dùng làm số đo** | Host bị một ứng dụng khác chiếm CPU (42–48 % khi rảnh); 4 lượt 8.000/5 s đều chưa đạt (3.207–4.208 ACK). Panel báo đúng "Chưa đạt". |

## Độ chính xác hẹn giờ bộ sinh tải (09/12/2026)

| Hạng mục | Trạng thái | Bằng chứng / giới hạn |
|---|---|---|
| Request cuối xuất phát đúng lịch | **Đạt (local)** | Timer 1 ms, spin 3 ms cuối, luồng phát TIME_CRITICAL, vùng không-GC trong lúc phát. 5/5 lượt 8.000/5 s: started 8.000, lag request cuối 0–0,001 ms, lag tối đa 1,26–1,75 ms (chỉ ở request đầu tiên); 5/5 ĐẠT ADR-009 (`results/burst-adr009-dispatch-precision-20261209-024747.json`). |
| Số lượt bị ảnh hưởng trước đây | **Đã ghi** | 7 lượt chỉ trượt vì started < 8.000: 6 lượt của bộ sinh tải bản semaphore và `69e3ba9796f6` (7.999, lag 5,625 ms). `docs/perf-log.md` mục G. |
