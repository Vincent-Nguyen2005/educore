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
