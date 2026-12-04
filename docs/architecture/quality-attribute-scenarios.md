# Quality Attribute Scenarios cho kiến trúc đích

**Ngày 28/11/2026; cập nhật kết quả 04/12/2026.** Các ngưỡng là mục tiêu, còn kết quả đo của hệ thống .NET nằm trong [báo cáo Phase 3 Part 2](../phase3-part2-report.md). Baseline có [S1–S10](../05-qa-scenarios.md). Không scenario nào được đánh dấu Done.

**Cập nhật 02/12/2026:** QA-03 đã có bằng chứng RLS SQL và HTTP cross-tenant cho các bảng .NET hiện có, nhưng thử nghiệm connection pool luân phiên dưới tải và tiêu chí toàn hệ thống chưa xong; scenario vẫn Pending. Xem [báo cáo Phase 2](../phase2-implementation-report.md).

**Đo Phase 4 Part 2 (04/12/2026):** [báo cáo và raw evidence](../phase4-part2-report.md) cho thấy 8K/55s thường đạt 8.000 ACK trước 60s và p95 503ms, nhưng 8K/5s chỉ đạt 4.435 ACK và có 4 commit không được client thấy ACK; QA-01 vẫn Fail. Noisy Neighbor A p95 giảm từ 11,33s xuống 1,64s khi B phát 2.000/10s, nhưng vẫn ~30× baseline A 55ms. QA-02 crash ở hai checkpoint đã thử đạt; offline mở lại browser process chỉ có app shell và draft, UI thi cần online login. QA-03 đạt 23 RLS assertions trên 17 bảng, gồm 100 yêu cầu A/B xen kẽ qua pool hai kết nối. QA-04 có notification plugin lifecycle và outage recovery đạt nhưng còn grading/dashboard extension; QA-05 vẫn thiếu plugin defaults và fault injection.

## QA-01 — 8.000 sinh viên nộp bài trong 60 giây

| Trường | Nội dung |
|---|---|
| Quality Attribute | Performance, reliability |
| Source of Stimulus | 8.000 sinh viên tham gia kỳ thi; client retry có thể làm số HTTP request lớn hơn 8.000 |
| Stimulus | Nộp bài hợp lệ trong 60 giây cuối, gồm trường hợp phần lớn request dồn trong vài giây |
| Environment | Lịch thi biết trước; tải autosave khác vẫn hoạt động; API/DB/worker có giới hạn tài nguyên |
| Artifact | Load balancer, submission API, PostgreSQL receipt/outbox, RabbitMQ, worker, status API |
| Response | Kiểm auth/tenant/attempt; commit receipt và outbox trong cùng transaction; chỉ sau commit trả 202; publisher confirm, retry; worker idempotent; client tra trạng thái |
| Response Measure | 8.000 receipt duy nhất/8.000 lượt nộp hợp lệ; p95 HTTP receipt <2s; 0 receipt đã ack mất; 0 bài xử lý trùng |
| Architectural Tactics | Pre-scale, connection pool có trần, backpressure 429/503 với Retry-After trước khi ack, durable outbox/queue, publisher confirm, consumer retry/DLQ, unique key |
| Acceptance Criteria | Sau khi drain queue, đối chiếu tập idempotency key và receipt trong DB bằng nhau; không tính 202 cho request chưa commit; báo lỗi nếu mất/trùng; p95 trên hạ tầng mục tiêu đạt ngưỡng |
| Phương pháp kiểm thử | k6 rải 8K/60s và spike 8K/5s riêng; thu raw timestamp, p50/p95/p99, CPU/RAM, connection, queue depth, DLQ; tắt API/worker/broker khi đang tải rồi đối chiếu DB |

Baseline đã có 8K/60s với p95 266,65ms trên laptop ngày 07/11/2026 bằng DB receipt + polling worker, **chưa có broker/outbox**. [Bằng chứng và giới hạn](../11-verification.md).

## QA-02 — API/server restart khi đang thi

| Trường | Nội dung |
|---|---|
| Quality Attribute | Availability, recoverability |
| Source of Stimulus | Operator, lỗi process/host hoặc deployment |
| Stimulus | API restart khi đang làm bài; worker và broker restart khi receipt pending |
| Environment | Sinh viên có thay đổi chưa đồng bộ, đã đồng bộ, hoặc đã nhận receipt 202 |
| Artifact | Client IndexedDB, autosave API, receipt/outbox, worker |
| Response | Client ghi local trước khi gửi, retry theo sequence/idempotency; đọc bản server sau reconnect và giải quyết theo sequence; receipt đã ack được truy vấn lại; worker tiếp tục từ hàng pending |
| Response Measure | RPO cho receipt đã ack = 0; RPO cho thay đổi chưa sync ≤ khoảng autosave đã công bố nếu thiết bị còn dữ liệu; RTO kỹ thuật mục tiêu <60s cho API single restart, cần đo thực |
| Architectural Tactics | Local persistence, periodic sync, retry/backoff, graceful shutdown, readiness/health, durable receipt/outbox, idempotent worker |
| Acceptance Criteria | Phân biệt UI “chỉ trên thiết bị”, “đã đồng bộ”, “đã xác nhận nộp”; sau restart không mất receipt đã ack, không ghi lùi autosave, có thời gian phục hồi đo được |
| Phương pháp kiểm thử | Gõ và ngắt mạng, restart API, reconnect, đối chiếu IndexedDB/DB; restart worker giữa xử lý; restart broker trước/sau publisher confirm; đo từ lúc mất kết nối đến lần sync thành công |

Không tuyên bố RPO=0 cho dữ liệu **chưa** được ghi ở server hoặc thiết bị. Baseline chỉ đã thử một trường hợp API restart và một bản nháp offline.

## QA-03 — Truy vấn thiếu điều kiện tenant

| Trường | Nội dung |
|---|---|
| Quality Attribute | Security, confidentiality, integrity |
| Source of Stimulus | Lỗi lập trình hoặc cấu hình của API/background job |
| Stimulus | SELECT/UPDATE/DELETE thiếu `WHERE tenant_id`, token-host mismatch, transaction không có tenant context, pool tái sử dụng connection |
| Environment | Hai tenant có bản ghi cùng kiểu; app role không là owner/superuser/BYPASSRLS |
| Artifact | Auth, tenant resolver, EF global filter, PostgreSQL FORCE RLS, audit |
| Response | Từ chối tenant context không hợp lệ; policy chỉ thấy/sửa hàng tenant hiện tại; WITH CHECK chặn INSERT/UPDATE sai tenant; audit truy cập bị từ chối |
| Response Measure | 0 bản ghi tenant B đọc/sửa/xóa từ context A; 0 bản ghi khi thiếu context; không rò context giữa các transaction pooled |
| Architectural Tactics | Host + JWT claim + membership, fail closed, ORM filter, RLS SELECT/INSERT/UPDATE/DELETE, least-privilege role, `SET LOCAL` trong transaction |
| Acceptance Criteria | Test PostgreSQL thật bằng app role trên cùng shared schema; SELECT không WHERE chỉ trả A; UPDATE/DELETE không WHERE không đổi B; INSERT/UPDATE tenant B bị chặn; context rỗng trả 0/deny |
| Phương pháp kiểm thử | Integration test qua Npgsql/psql trong 2 transaction luân phiên A/B cùng pool; dùng SQL cố ý bỏ predicate; đối chiếu row count/snapshot cả hai tenant; kiểm `rolbypassrls=false` và owner khác app role |

Baseline database-per-tenant có test role A không CONNECT được DB B, **không phải** test RLS. Chỉ chạy QA-03 sau migration shared schema đã được phê duyệt.

## QA-04 — Công thức điểm riêng cho tenant mới

| Trường | Nội dung |
|---|---|
| Quality Attribute | Modifiability, correctness |
| Source of Stimulus | Tenant administrator theo quy chế đã phê duyệt |
| Stimulus | Đặt 10% chuyên cần + 30% giữa kỳ + 60% cuối kỳ; sau đó rollback một version |
| Environment | Có điểm lịch sử đã công bố và nhiều công thức tenant khác |
| Artifact | Formula config, validator, grading service, version/publish history, audit |
| Response | Kiểm key và trọng số 0–100, tổng =100, tạo version bất biến; preview trên dữ liệu mẫu; publish/rollback theo quyền; điểm lịch sử giữ formula_version và chỉ recompute theo quy trình duyệt |
| Response Measure | Cấu hình mới có hiệu lực không deploy core; kết quả ví dụ 100/80/70 = 76.00; 0 điểm lịch sử đổi âm thầm |
| Architectural Tactics | Config-driven whitelist/rule engine giới hạn, immutable versions, optimistic concurrency, audit, rollback bằng active-version pointer |
| Acceptance Criteria | Test invalid weights/rounding, publish và rollback; tenant B không bị đổi; điểm lịch sử giữ version và giá trị |
| Phương pháp kiểm thử | Unit test validator/calculator, integration test hai tenant và transaction publish/rollback, đối chiếu snapshot điểm trước/sau |

Baseline hiện đọc công thức version 1 và tính đúng 76/78; chưa có API publish/rollback hay lịch sử điểm.

## QA-05 — Onboard tenant trong một ngày

| Trường | Nội dung |
|---|---|
| Quality Attribute | Operability, deployability |
| Source of Stimulus | Super Administrator nhận yêu cầu mở trường mới |
| Stimulus | Tạo tenant, subdomain, admin, quota, công thức, plugin mặc định và kích hoạt |
| Environment | Thông tin pháp lý, DNS và hạ tầng cần thiết đã sẵn sàng |
| Artifact | Tenant catalog, migration runner, identity, configuration, readiness smoke test |
| Response | Sinh ID; reserve subdomain; seed cấu hình; tạo tài khoản/role; migrate nếu cần; test isolation/login/API; chỉ active sau khi tất cả bước thành công; có log và retry an toàn |
| Response Measure | Từ yêu cầu hợp lệ đến active ≤24h; không sửa/deploy core; 0 tenant active với bootstrap dở dang |
| Architectural Tactics | Idempotent onboarding workflow, state machine, migration version tracking, compensating action, smoke test, audit |
| Acceptance Criteria | Tenant mới truy cập được bằng subdomain và role riêng; tenant cũ không thấy dữ liệu mới; lỗi ở mỗi bước giữ tenant inactive và retry không tạo trùng |
| Phương pháp kiểm thử | Chạy onboarding từ môi trường sạch, bấm giờ; inject lỗi DNS/migration/seed/plugin; kiểm catalog, role, dữ liệu và trạng thái sau retry |

Baseline hai tenant được tạo bằng init script lúc khởi tạo volume; chưa có onboarding runtime.

## Bằng chứng Phase 3 (04/12/2026)

QA-03: `tests/EduCore.RlsTests` đạt **19 xác nhận** trên PostgreSQL thật bằng `educore_app`: FORCE RLS và bốn policy trên **14 bảng**, FK ghép tenant, SQL bỏ điều kiện tenant, từ chối ghi chéo tenant, context thiếu/sai, hai transaction A/B đồng thời và tái sử dụng cùng physical connection không rò context. `tests/integration-dotnet.ps1` cũng đạt kiểm tra JWT mismatch và CRUD chéo tenant. QA-03 vẫn In Progress cho đến khi kiểm tra pool dưới tải và thu hồi membership. ADR-008 vẫn Proposed.

| QA-03 acceptance criterion | Kết quả 04/12/2026 | Bằng chứng |
|---|---|---|
| App role không owner/superuser/BYPASSRLS; 14 bảng FORCE RLS | PASS trong local test | `tests/EduCore.RlsTests/Program.cs` |
| SELECT raw SQL không tenant predicate; context thiếu/sai | PASS trong local test | `tests/EduCore.RlsTests/Program.cs` |
| INSERT/UPDATE chéo tenant; UPDATE/DELETE thiếu tenant predicate | PASS trong local test; DELETE trên `questions` rollback để giữ FK | `tests/EduCore.RlsTests/Program.cs` |
| Context A/B trên cùng physical connection và đồng thời | PASS trong local test | `tests/EduCore.RlsTests/Program.cs` |
| JWT tenant mismatch, body spoof và CRUD chéo tenant | PASS trong local test | `tests/integration-dotnet.ps1` |
| Membership revocation, pool dưới tải, bảng mới về sau | Chưa kiểm chứng | Pending |

QA-01: receipt/outbox trong cùng transaction, RabbitMQ persistent quorum queue/publisher confirms, worker ack sau commit, Redis cache đề thi theo tenant. E2E bình thường, broker outage và worker outage PASS. Load thật 8.000/60s đạt 8.000 HTTP 202, xử lý đủ 8.000, 0 mất/trùng, drain 162,74s; thời gian gửi thực 80,77s và p95 2.737ms. **QA-01 Fail** vì vượt ngưỡng 60s và p95 2s. Burst 8.000/5s cũng không đạt; [raw results](../phase3-part2-report.md) ghi chi tiết.

QA-02: autosave server và localStorage đã triển khai; API restart RTO 9,29s và phục hồi đáp án PASS. Browser offline, crash giữa commit/ACK chưa kiểm chứng. **In Progress**.

QA-04: công thức A=8,2/B=8,3, validation, publish/rollback, audit, snapshot PASS; plugin lifecycle chưa triển khai. **In Progress**.

QA-05: Tenant C tạo trong 18,68s không redeploy core, login/cách ly/idempotent rerun PASS; DNS, plugin default và fault injection chưa kiểm chứng. **In Progress**.

## Phase 4 observed status (04/12/2026)

The [Phase 4 report](../phase4-report.md) records browser QA-02 offline reload, reconnect, submit and PostgreSQL reconciliation, plus a 409 server deadline and A/B browser isolation. The implemented client uses `localStorage`, not IndexedDB as the target scenario text anticipated. Browser process close/reopen and commit/ACK crash remain untested, so QA-02 is In Progress. QA-01's three 8K/55s runs meet normal-load timing but the 8K/5s spike fails; QA-01 remains Fail/In Progress. QA-03/04/05 retain their prior In Progress status.
The same report records a noisy-neighbor benchmark: Tenant A p95 increased from 109.30 ms alone to 11,657.43 ms while Tenant B scheduled 2,000 submissions in 10 seconds. Receipt integrity passed but latency isolation failed; mitigation and a matched rerun remain open.
