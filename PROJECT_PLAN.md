# Kế hoạch thực hiện EduCore

**Ngày rà soát:** 28/11/2026. **Trạng thái:** đang triển khai, chưa đạt tiêu chí hoàn thành của prompt. Các kết quả đo ngày 07/11/2026 là bằng chứng của cấu hình prototype cũ; không suy ra kết quả của kiến trúc mới.

## Hiện trạng và quyết định chuyển tiếp

Repository đã có Flask API, PostgreSQL database-per-tenant, worker quét bảng receipt, plugin QR qua HTTP, giao diện thi tối giản, tài liệu SAD/ATAM/ADR và số đo tải cục bộ. Giữ các file này làm baseline có thể chạy và kiểm chứng. Yêu cầu mới đề xuất React/TypeScript, ASP.NET Core/EF Core, shared schema + RLS, RabbitMQ và Redis. Đây là **thay đổi kiến trúc lớn**; không coi baseline Python là đã đáp ứng. ADR-001 hiện chọn database-per-tenant; nhóm cần quyết định chính thức sau so sánh trade-off, rồi triển khai và kiểm thử một mô hình nhất quán. Không đổi ADR chỉ để khớp tên công nghệ.

Đề xuất đích: modular monolith ASP.NET Core, React/TypeScript, worker độc lập, PostgreSQL shared schema với `tenant_id` + RLS (tenant lớn có thể chuyển DB riêng), Redis cho dữ liệu đọc tạm, RabbitMQ cho xử lý sau khi receipt đã commit, plugin ngoài tiến trình qua HTTP. Mọi thao tác dữ liệu tenant phải dùng context đã xác thực; app DB role không là owner, superuser hay BYPASSRLS. Dùng transactional outbox để receipt và sự kiện queue có cùng ranh giới bền vững. Cần ADR mới trước khi chuyển baseline. Lưu ý RLS không tự bảo vệ nếu role hoặc tenant context bị cấu hình sai.

## Phase, đầu ra và cổng kiểm chứng

| Phase | Đầu ra cụ thể | Cổng kiểm chứng | Trạng thái |
|---|---|---|---|
| 1. Yêu cầu/stakeholder | Stakeholder, use case, ma trận truy vết | Review phạm vi và ID yêu cầu | Đang làm |
| 2. Phỏng vấn/variation | Mẫu phỏng vấn ≥2 người, bảng so sánh 2 tenant | Người thật xác nhận quy chế; không dùng dữ liệu mô phỏng làm bằng chứng | Pending |
| 3. Quality attributes | QA-01..05 đủ 11 trường | Review tiêu chí đo và test | Đang làm |
| 4. Kiến trúc/ADR | So sánh tenancy, plugin, submission; ADR; view nhất quán | Quyết định mô hình data và stack được nhóm duyệt | Pending |
| 5. Database/RLS | Migration, role, policy, constraint tenant kép | PostgreSQL thật: thiếu WHERE vẫn không đọc/sửa/xóa chéo tenant | Pending |
| 6. Backend | Tenant/auth/RBAC, học vụ, thi, grading, plugin registry | Build + unit/integration test | Pending |
| 7. Frontend | Login, dashboard, học vụ, thi, autosave, plugin/formula | Browser test online/offline, responsive | Pending |
| 8. Plugin | Contract + lifecycle + plugin mẫu ngoài tiến trình | Bật/tắt/cài/gỡ không deploy core; fault test | Pending |
| 9. Submission | Durable receipt, outbox, broker, worker, idempotency | Restart API/worker/broker; không mất receipt đã ack | Pending |
| 10. Deployment | Docker Compose và cấu hình bí mật/health | `compose up`, seed 2 tenant, smoke test | Pending |
| 11. Test | Unit, integration, security, traceability | Test report có raw evidence | Pending |
| 12. Tải/phục hồi | k6 baseline/load/spike/stress/soak, 8K/60s | Đối chiếu DB sau drain; ghi p95/p99 và giới hạn máy | Pending |
| 13. Báo cáo/sơ đồ | Báo cáo Việt ngữ và diagram khớp code | Peer review, không ghi PASS chưa chạy | Pending |
| 14. Demo/bảo vệ | Kịch bản demo, ≥30 câu trả lời gắn hiện vật | Chạy thử end-to-end và review nhóm | Pending |

## Thứ tự ưu tiên kỹ thuật

1. Chốt ADR tenancy/stack. Mọi migration tiếp theo phụ thuộc quyết định này.
2. Xây auth + tenant context + DB policy và test cách ly trước khi mở CRUD học vụ.
3. Làm receipt/outbox/worker cùng test restart trước khi tối ưu hiệu năng.
4. Hoàn thiện hai tenant, công thức/version, học vụ, giao diện và plugin lifecycle.
5. Chạy test thực, ghi kết quả và cập nhật ma trận, SAD, slide.

## Rủi ro và điều kiện ngoài repo

- Phỏng vấn, quy chế thật, phê duyệt ADR và peer review cần người tham gia; hiện **Pending**.
- Baseline dùng demo key, không có JWT/RBAC; không đưa lên Internet.
- Baseline test 8K/60s dùng payload nhỏ và một tenant trên laptop; cần chạy lại trên hệ thống đích có TLS/auth/autosave.
- PostgreSQL init script chỉ chạy với volume mới. Mọi thay đổi schema hiện hữu phải dùng migration, không xóa dữ liệu để “kiểm thử”.

Theo dõi chi tiết ở [TASKS.md](TASKS.md) và [ma trận truy vết](docs/requirements/traceability-matrix.md).
