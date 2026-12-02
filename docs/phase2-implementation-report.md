# EduCore Phase 2 — báo cáo triển khai 02/12/2026

## Trạng thái

Hệ thống .NET/React mới chạy song song với prototype Python. **Chưa đạt Definition of Done của Phase 2 đầy đủ.** Đã triển khai và chạy PostgreSQL shared schema với FORCE RLS, ASP.NET Core API JWT/RBAC, CRUD sinh viên/học phần/giảng viên/học kỳ, frontend React dùng API thật và Docker PostgreSQL/API/web. Chưa có lớp, ghi danh, exam/grading .NET, refresh token, RabbitMQ/Redis, worker mới và các bài QA/kiến trúc đầy đủ.

## File tạo mới chính

- Backend: `EduCore.slnx`, `src/EduCore.Domain/Entities.cs`, `src/EduCore.Infrastructure/{EduCoreDbContext,TenantCatalog,TenantContext,TenantDbSession}.cs`, `src/EduCore.Api/{Program,AcademicEndpoints,TenantResolutionMiddleware,TokenService,PasswordService,ApiExceptionHandler}.cs`, project files, Dockerfile.
- Database: `database/migrations/001_dotnet_shared_schema.sql`, `002_academic_catalog.sql`, `database/tests/rls-dotnet.sql`, `infrastructure/docker/net-db-init/01-init.sh`.
- Frontend: `frontend/package.json`, `package-lock.json`, `tsconfig.json`, `vite.config.ts`, `index.html`, `src/{main,App,AcademicCatalog,style}`, `Dockerfile`, `Dockerfile.local`, `nginx.conf`.
- Deployment/tests: `compose.dotnet.yaml`, `.env.dotnet.example`, `.dockerignore`, `scripts/run-dotnet-local.ps1`, `scripts/start-dotnet-stack.ps1`, `tests/EduCore.UnitTests/`, `tests/integration-dotnet.ps1`.
- Tài liệu Phase 2: `PROJECT_PLAN.md`, `TASKS.md`, `docs/requirements/traceability-matrix.md`, `docs/security/threat-model.md`, `adr/007-dotnet-shared-schema-implementation.md` và báo cáo này.

## File đã sửa

`README.md`, `.gitignore`, `adr/README.md`, `docs/requirements/traceability-matrix.md`, `docs/security/threat-model.md`, `TASKS.md`, `src/EduCore.Api/Program.cs`, `src/EduCore.Domain/Entities.cs`, `src/EduCore.Infrastructure/EduCoreDbContext.cs`, `frontend/src/App.tsx`, `compose.dotnet.yaml`, `database/tests/rls-dotnet.sql`, `tests/integration-dotnet.ps1` được cập nhật trong quá trình triển khai nhiều bước. Prototype Python, `compose.yaml` và database cũ không bị sửa.

## Bằng chứng đã chạy

| Kiểm tra | Kết quả |
|---|---|
| `dotnet build EduCore.slnx --no-restore` | PASS; 0 warning, 0 error |
| `dotnet test EduCore.slnx --no-restore --verbosity quiet` | PASS 4/4 xUnit |
| `npm.cmd run build` tại `frontend/` | PASS; Vite 7.3.8, 30 modules transformed |
| `database/migrations/001_dotnet_shared_schema.sql` | Được init PostgreSQL mới áp dụng; 3 bảng đầu |
| `database/migrations/002_academic_catalog.sql` | Đã chạy `psql -v ON_ERROR_STOP=1`; COMMIT, 2 bảng mới |
| `database/tests/rls-dotnet.sql` | PASS qua `psql -v ON_ERROR_STOP=1`, role `educore_app` |
| `tests/integration-dotnet.ps1 -BaseUrl http://127.0.0.1:5174` | PASS qua nginx proxy; JWT, tenant mismatch, CRUD cách ly A/B cho bốn loại dữ liệu |
| `scripts/start-dotnet-stack.ps1` | PASS publish .NET, build React, Docker build API/web và chạy container |
| `GET http://127.0.0.1:8082/health/ready` | HTTP 200, `{"status":"ready"}` |
| Browser tại `http://127.0.0.1:5174` | Trang login React render; chưa chạy luồng browser sau đăng nhập |

Lần build Dockerfile nhiều giai đoạn ban đầu thất bại ở `dotnet restore`: NuGet báo `NU1301`, chứng chỉ `PartialChain` trong container. Compose hiện dùng Dockerfile local đóng gói bản publish/build trên máy; `scripts/start-dotnet-stack.ps1` thực hiện đủ các bước. Dockerfile nhiều giai đoạn vẫn giữ để dùng nơi CA đúng.

## API hiện có

- `POST /api/auth/login` — login theo tenant, nhận JWT.
- `GET /api/students/`, `GET /api/students/{id}`, `POST /api/students/`, `PUT /api/students/{id}`, `DELETE /api/students/{id}`.
- Cùng mẫu CRUD ở `/api/courses`, `/api/lecturers`, `/api/semesters`.
- `GET /api/version`, `GET /health/live`, `GET /health/ready`, `GET /openapi/v1.json`.

API học vụ yêu cầu JWT với role `TenantAdmin` hoặc `Registrar`. Login và request dùng `X-Tenant-Slug: a` hoặc `b` tại local; server so khớp tenant trong JWT với tenant resolution. Body `TenantId` không được dùng làm nguồn quyền. Danh sách tối đa 200 mục hiện chưa có phân trang.

## Container ở cuối đợt

- Stack mới: `neducore-net-db-1` Up healthy (5434 localhost), `neducore-net-api-1` Up (8082), `neducore-net-web-1` Up (5174 localhost).
- Stack Python cũ: `neducore-api-1`, `neducore-db-1` healthy, `neducore-worker-1`, `neducore-qr-plugin-1` vẫn Up. Chưa có RabbitMQ/Redis của stack mới.

## Khởi chạy

1. Cài .NET SDK 10, Node 24 và Docker Desktop. Tạo `.env.dotnet` từ `.env.dotnet.example`, điền bí mật ngẫu nhiên; không commit file này.
2. Chạy `npm.cmd ci` trong `frontend/` nếu chưa có `node_modules`. Trên máy có CA hệ thống cho npm, đặt `NODE_OPTIONS=--use-system-ca` nếu cần.
3. Tại root chạy `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/start-dotnet-stack.ps1`.
4. Mở `http://127.0.0.1:5174`; chọn tenant A/B và đăng nhập bằng `DEMO_ADMIN_EMAIL`/`DEMO_ADMIN_PASSWORD` trong `.env.dotnet`. Script seed đã tạo tài khoản TenantAdmin cho hai tenant từ các biến môi trường; không ghi mật khẩu vào tài liệu.

## Trạng thái task

- Done trong phạm vi hiện có: nền tảng backend, migration 001/002 đã áp dụng, RLS cho năm bảng, build .NET/React, xUnit và HTTP integration đã chạy.
- In Progress: JWT/RBAC đầy đủ, module học vụ, frontend, Docker stack, QA và tài liệu kiến trúc.
- Pending: lớp/ghi danh, exam/grading .NET, refresh/logout, RabbitMQ/Redis, transactional outbox, E2E browser đầy đủ, performance/restart/quality scenarios, C4/AWS/ERD hoàn chỉnh và stakeholder review.
- Blocked do môi trường: Dockerfile nhiều giai đoạn restore NuGet bị CA `PartialChain`; đường build local đã chạy thành công. Xác nhận quyết định chuyển tenancy từ ADR-001 sang shared schema còn chờ nhóm, xem ADR-007.
