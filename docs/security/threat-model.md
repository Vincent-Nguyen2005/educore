# STRIDE Threat Model — EduCore

**Ngày 28/11/2026.** Đây là phân tích cho kiến trúc đích trong [kế hoạch](../../PROJECT_PLAN.md); mitigation ghi ở cột “đề xuất” chưa được coi là đã chạy. Likelihood/impact là đánh giá định tính cần nhóm review. Trust boundary: browser → API; API → tenant catalog/DB; API → broker/cache; core → plugin process. Không log password, JWT, câu trả lời bài thi hoặc dữ liệu cá nhân thừa.

| ID / STRIDE | Asset, threat và attack surface | Likelihood / Impact / Risk | Mitigation đề xuất | Verification test / trạng thái |
|---|---|---|---|---|
| T1 Spoofing | JWT giả, sai issuer/audience, claim tenant khác host; API auth | Cao / Cao / Cao | Verify signature/issuer/audience/expiry; host + claim + membership; fail closed; key rotation | JWT tamper, expired, host mismatch; Pending |
| T2 Elevation | Tenant admin gọi API super admin hoặc đổi `tenant_id` body | Cao / Cao / Cao | RBAC theo action; tenant từ server context; deny-by-default; audit | Admin A thử bật plugin B, đổi tenant body; Pending |
| T3 Information Disclosure | Query thiếu WHERE đọc dữ liệu tenant khác trong shared schema | Trung / Rất cao / Cao | EF global filter + FORCE RLS, app role không owner/BYPASSRLS, `SET LOCAL` trong transaction | PostgreSQL thật SELECT không WHERE, pool A→B→A; Pending |
| T4 Tampering | UPDATE/DELETE hoặc FK ghép student A với course B | Trung / Cao / Cao | RLS USING/WITH CHECK; FK/PK gồm tenant_id; transaction | UPDATE/DELETE không WHERE, cross-tenant FK; Pending |
| T5 Tampering | SQL injection qua filter/sort/raw query | Trung / Cao / Cao | Parameterized SQL, allowlist order fields, least privilege | Payload injection và review raw SQL; Pending |
| T6 Information Disclosure | Redis key thiếu tenant prefix, cache poisoning | Trung / Cao / Cao | Key `tenant:{id}:...`; auth trước cache; TTL, test phân vùng | A/B cùng resource ID lấy cache; Pending |
| T7 Tampering | Queue message giả/sửa tenant, replay event | Trung / Cao / Cao | Broker ACL, TLS, signed/validated envelope, DB lookup tenant/receipt, idempotent consumer | Publish message sai tenant/replay; Pending |
| T8 Denial of Service | 8K request dồn, noisy neighbor chiếm pool/worker | Cao / Cao / Cao | Pre-scale, per-tenant rate/queue quota, bounded pools, backpressure, metrics | Spike 8K/5s và A tải cao trong khi B dùng bình thường; Pending |
| T9 Tampering | Plugin độc hại yêu cầu quyền quá scope, SSRF, dữ liệu bài thi | Trung / Rất cao / Cao | Approval manifest, scoped contract, egress allowlist, no DB credential, timeout/resource limit | Plugin permission escalation/SSRF/crash; Pending |
| T10 Repudiation | Admin đổi công thức hoặc sinh viên tranh chấp thời điểm nộp | Trung / Cao / Cao | Audit append-only, correlation ID, receipt timestamp server sau commit, immutable formula version | Đối chiếu audit/receipt, test thay đổi sau publish; Pending |
| T11 Tampering | Submission replay cùng hoặc khác key tạo điểm trùng | Cao / Cao / Cao | Unique tenant+student+exam+idempotency key; attempt state; worker idempotent | Retry đồng thời, replay sau processed, conflict payload; Baseline chỉ test lặp tuần tự |
| T12 Information Disclosure | Log lộ token, đáp án, password, plugin payload | Trung / Cao / Cao | Structured logging theo allowlist, redaction, retention và access control | Quét log sau auth/submit/error; Pending |

## Các điểm chưa giải quyết trong baseline

Baseline dùng demo key và hai DB riêng; chưa có JWT, RBAC, RLS, Redis, RabbitMQ hoặc plugin permission manifest. Role tenant A không CONNECT vào DB B đã được kiểm chứng trong [verification](../11-verification.md), nhưng không thay thế test T1–T12. Trước khi public demo, giới hạn truy cập trong máy/lab và thay key demo theo môi trường.

## Cập nhật kiểm chứng .NET — 02/12/2026

T1: JWT thiếu/sai và tenant claim không khớp host/header đã bị từ chối (401/403) trong `tests/integration-dotnet.ps1`. Chưa kiểm thử clock expiry bằng token hết hạn tự tạo, revocation hay key rotation. T2: Body chứa `TenantId` khác được bỏ qua khi tạo sinh viên; vai trò chỉ TenantAdmin/Registrar được cấp API học vụ. Chưa có super admin/plugin permission. T3/T4: `database/tests/rls-dotnet.sql` PASS cho truy vấn thiếu WHERE, context thiếu, INSERT sai tenant, UPDATE/DELETE; `tests/integration-dotnet.ps1` PASS cho truy cập chéo qua HTTP. Bảng mới có FORCE RLS. Chưa có FK liên bảng hoặc kiểm thử connection pool dưới tải, nên T4 vẫn chưa đóng. T6/T7 và T8–T12 còn Pending cho stack .NET.
