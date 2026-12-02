# ADR-007 — Triển khai .NET song song với prototype Python

**Trạng thái:** Proposed, cần nhóm xác nhận trước khi coi là kiến trúc đích. **Ngày:** 02/12/2026.

## Bối cảnh

Prototype Python trong ADR-001 dùng database riêng cho từng tenant và vẫn hoạt động. Prompt Phase 2 yêu cầu kiểm chứng shared schema, `tenant_id` và PostgreSQL Row-Level Security. SQL RLS tham chiếu trước đây chưa được áp dụng. Không thể coi baseline Python là bằng chứng cho RLS.

## Quyết định triển khai hiện tại

Hệ thống .NET mới dùng database và volume Docker riêng (`net-db`) với shared schema. Các bảng `app_users`, `students`, `courses`, `lecturers`, `semesters` có khóa `(TenantId, Id)`, chính sách `FORCE ROW LEVEL SECURITY` và chính sách riêng cho SELECT/INSERT/UPDATE/DELETE. Role ứng dụng `educore_app` không là owner, không superuser và không có BYPASSRLS. API lấy tenant từ host/header được đối chiếu với JWT, rồi đặt `app.tenant_id` bằng `set_config(..., true)` trong transaction cho từng thao tác DB. Sau commit/rollback, setting cục bộ được giải phóng khi connection quay lại pool.

Prototype Python và volume cũ không được thay đổi. Quyết định chuyển toàn hệ thống từ database-per-tenant sang shared schema cần stakeholder xác nhận; phần này hiện là nhánh triển khai song song để kiểm chứng mục tiêu RLS.

## Bằng chứng và giới hạn

`database/tests/rls-dotnet.sql` đã PASS với role ứng dụng cho truy vấn thiếu WHERE, context thiếu, ghi sai tenant. `tests/integration-dotnet.ps1` đã PASS qua web proxy Docker cho JWT, tenant mismatch và CRUD xuyên tenant. Đã build .NET và React; Compose PostgreSQL/API/web chạy. Chưa kiểm chứng pooling dưới tải, các module còn thiếu, RabbitMQ/Redis, worker và môi trường AWS.
