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

## Kiểm chứng Phase 3 (04/12/2026)

T3/T4: `tests/EduCore.RlsTests` đạt 15 xác nhận bằng `educore_app` trên PostgreSQL thật, gồm FORCE RLS cho năm bảng, SQL trực tiếp, context thiếu/sai, ghi chéo tenant, A/B đồng thời và tái sử dụng physical connection. Kiểm thử JWT và CRUD qua HTTP cũng đạt. Rủi ro vẫn mở đối với bảng mới, FK liên tenant, thu hồi membership và pool dưới tải.

## Cập nhật Phase 3 Part 2 — 04/12/2026

- T3/T4: RLS runner mới đạt 19 assertions trên 14 bảng tenant với bốn policy, role tối thiểu, FK ghép tenant, context thiếu/sai, truy vấn SQL bỏ tenant predicate và tái sử dụng physical connection. Thu hồi membership và pool dưới tải vẫn mở.
- T6/T7: Redis key chứa tenant ID; worker tra tenant catalog và receipt trong PostgreSQL trước xử lý, có retry/DLQ. Chưa thử cache collision A/B hoặc message giả/replay độc lập.
- T8: load 8K/60s mất 80,77s và p95 2,737s; burst 8K/5s thất bại. Per-tenant rate limiter đã thêm nhưng không quan sát được HTTP 429 trong burst, nên chưa coi mitigation đủ hiệu quả. Noisy neighbor vẫn Pending.
- T10/T11: grade formula audit và receipt server timestamp hiện có; retry cùng idempotency key PASS. Burst có 12 commit không nhận được 202 ở client; tra trạng thái/retry theo cùng key là cần thiết. Chưa thử retry đồng thời hoặc crash đúng cửa sổ commit/ACK.
- T9/T12: plugin .NET chưa có registry, manifest hay sandbox; cần giới hạn quyền truy cập trước khi nhận plugin bên ngoài. Chưa quét log toàn diện.

## Phase 4 offline client boundary (04/12/2026)

The Service Worker caches only generated HTML and hashed JS/CSS assets. Browser inspection found no `/api` cache entry after login, autosave, offline reload and submit. The authenticated tenant/student IDs scope the local draft and last-attempt pointer. A different student and a Tenant B student could not view Tenant A's draft through the UI; Tenant B's request for Tenant A's attempt returned 404. The server rejected a late submit with 409. These are local browser observations, not proof against XSS or physical access to the browser profile.

Residual threat: exam questions and answers are stored as plain `localStorage` values so a script executing on the same origin or someone with device profile access can read them. Session tokens are held in `sessionStorage` during a student session. Before production, require a reviewed client storage policy, XSS defenses/CSP, shared-device logout policy, and a retention/deletion rule for drafts. Do not treat scoped keys as encryption or access control. The Service Worker itself does not cache these values.

## Phase 4 Part 2 security evidence (04/12/2026)

The submission concurrency gate partitions by authenticated server tenant context and retains the existing token bucket, JWT checks, PostgreSQL FORCE RLS and durable outbox. It reduces one tenant's ability to consume all app DB connections but does not eliminate CPU contention; A p95 was still ~30× standalone in the final local test. A 429 never denotes a durable receipt. Four burst submissions committed without client ACK, reinforcing idempotent retry/status lookup. The browser close/reopen trial showed the cached shell and draft persist, while exam UI requires reauthentication; localStorage still exposes plain exam data to code/device-profile access. Worker crash injection is gated by a separate `FaultTest` environment, explicit enable flag, and exact receipt ID; normal API requests cannot select a checkpoint. The two crash tests each recovered to one submission and receipt. Membership revocation, plugin SSRF/permission boundaries and backup protection remain open.

## Notification plugin boundary, 04/12/2026

The notification provider is a separate .NET process with no published host port and a separate persistent journal. The dispatcher uses a fixed internal URI, sends only tenant/receipt/plugin IDs and event type, signs each request with a separate HMAC key, and never passes JWTs, answers or student records. The provider rejects an invalid signature. Installation and lifecycle endpoints require TenantAdmin and tenant context; installations, delivery state and audit have FORCE RLS. The application DB role has read-only access to the global approved catalog. Operator approval uses an exact manifest allowlist and PostgreSQL admin access. These controls reduce the current SSRF and privilege surface for the one supported provider. Arbitrary third-party plugin code, grading/dashboard extensions, key rotation, forged/replayed signed requests and plugin supply-chain review remain unimplemented or untested. A compromised Docker host or shared key could still forge notifications. The plugin outage test confirmed core receipt processing continued while the provider was stopped and delivery retried after restart.
