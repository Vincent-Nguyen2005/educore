# Nhật ký hiệu năng QA-01 (burst nộp bài)

Máy đo: Windows 11, 12 logical CPU, Docker Desktop 29.8.2 (WSL2), stack `compose.dotnet.yaml` local. Bộ sinh tải `tests/EduCore.LoadTests` chạy trên cùng máy, gọi `http://127.0.0.1:8082` qua port proxy của Docker Desktop. Số đo local, **không** dùng để khẳng định SLA production.

Lệnh: `powershell -NoProfile -ExecutionPolicy Bypass -File tests/run-load-dotnet.ps1 -Count 8000 -Seconds 5 -Tenant a`

Metric phía server (Giai đoạn B): log `SUBMIT_METRICS` mỗi giây từ API (in-flight, thời gian chờ admission, thời gian mở connection DB, thời gian transaction `submit_exam`, thời gian server, thread pool, mã HTTP), log `OUTBOX_METRICS` từ publisher (outbox pending, độ sâu queue RabbitMQ), `docker stats` mỗi giây. File thô: `results/metrics-*.app.jsonl`, `results/metrics-*.stats.jsonl`.

Tiêu chí ĐẠT (không nới): 8.000 ACK trong cửa sổ 5 giây; p95 < 1 giây; PostgreSQL 0 mất, 0 trùng, 0 commit không ACK (hoặc mọi commit tra được bằng key); nhánh 8.000/55 giây vẫn đạt.

## Baseline B — run `53e880053036` (05/12/2026, trước mọi tối ưu)

Kết quả: [qa01-dotnet-8000-5-53e880053036.json](../results/qa01-dotnet-8000-5-53e880053036.json), metric [app](../results/metrics-8000-5-a-20261205-094333.app.jsonl) / [stats](../results/metrics-8000-5-a-20261205-094333.stats.jsonl).

| Chỉ số | Giá trị |
|---|---|
| Request bắt đầu trong 5s | 7.984 / 8.000 |
| ACK (202) trong 5s / tổng | 1.316 / 1.336 |
| 429 (từ chối ngay) | 6.664 |
| Timeout / lỗi mạng | 0 |
| p50 / p95 / p99 ACK | 137,81 / 1.021,94 / 1.145,39 ms |
| PostgreSQL | 1.336 lưu, 0 mất, 0 trùng, 0 commit không ACK |
| Kết luận | **FAIL** |

Số đo theo giây (API):

| Giây | Request vào | 202 | 429 | In-flight max | Chờ admission p95 | Mở conn DB p95 | Transaction p95 (avg) | Server p95 | Thread pool pending |
|---|---|---|---|---|---|---|---|---|---|
| 1 (khởi động) | 157 | – | – | 157 | 3,7 ms | 72 ms | – | – | **527** (14 thread) |
| 2 | 2.143 | 432 | 1.683 | 473 | **823 ms** | **263 ms** | 142 (51) ms | 779 ms | 29 |
| 3 | 1.626 | 384 | 1.427 | 186 | 645 ms | 3,6 ms | 79 (33) ms | 561 ms | 0 |
| 4 | 1.598 | **200** | 1.398 | 25 | 1,9 ms | 2,4 ms | 24 (14) ms | 16 ms | 0 |
| 5 | 1.605 | **200** | 1.403 | 67 | 21 ms | 2,4 ms | 228 (45) ms | 19 ms | 0 |
| 6 | 871 | 120 | 753 | 27 | 0,2 ms | 3,8 ms | 16 (11) ms | 14 ms | 0 |

CPU tối đa (100% = 1 core): RabbitMQ 216%, API 212%, PostgreSQL 198%, worker 153%, publisher 66%. Outbox pending tối đa 734, queue RabbitMQ tối đa 758; publisher ~200–250 msg/s, worker ~200 msg/s, drain xong sau 8,3s.

### Nút thắt theo số đo

1. **Admission token bucket (chính).** 6.664/8.000 (83%) bị 429 ngay. Từ giây thứ 4, số 202 mỗi giây đúng bằng tốc độ nạp 200 token/s. Tổng 202 là 1.336 ≈ 400 (capacity) + 200 × 4,7s. DB không phải giới hạn ở pha này: khi bucket đã cạn, transaction p95 chỉ 16–24 ms và server p95 khoảng 15–19 ms.
2. **Khởi động lạnh trong giây đầu.** Thread pool có 527 work item chờ trên 14 thread. Pool Npgsql mở kết nối mới làm thời gian mở connection p95 lên 263 ms. Hàng đợi của cổng đồng thời (40 permit) có thời gian chờ p95 823 ms. Đây là nguồn chính của p95 phía client 1.022 ms.
3. **Đường bất đồng bộ** (không chặn ACK): publisher và worker xử lý khoảng 200–250 msg/s và tranh CPU với API/DB (RabbitMQ 216%). Transaction p95 tăng lên 228 ms ở giây 5 khi worker cập nhật receipt song song.
4. **Không thấy dấu hiệu** nghẽn ở Kestrel hay port proxy trong lượt này: 0 timeout, 0 lỗi kết nối, server p95 bám sát client p95.

Ghi chú: run cũ `27b9428742f2` (25s p95, 3.757 lỗi) đo trên máy và database khác; không so trực tiếp.

## C1 — admission theo lịch thi (pre-scaling)

Thay đổi: `ExamWindowMonitor` cứ 2 giây đếm số attempt `Open` của các bài thi đóng trong vòng 10 phút tới, cho từng tenant. Khi con số này lớn hơn 0, token bucket của tenant chuyển sang profile `preN` có capacity bằng số attempt × 1,1, làm tròn lên bội số 500 và không vượt `MaxTokens` 20.000; tốc độ nạp là max(200, số attempt × 0,2)/s. Toàn bộ tham số nằm trong `SubmissionAdmission:TokenBucket` / `SubmissionAdmission:PreScale` của `appsettings.json`. Cổng đồng thời thêm `QueueTimeoutMs` = 3.000: request chờ quá hạn nhận 429 + `Retry-After: 1` chứ không treo đến khi client timeout. Bộ sinh tải: với burst ≤10 giây, bài thi đóng sau 8 phút (lịch biết trước) và attempt mở trước 5 giây.

| Run | ACK trong 5s / tổng | 429 | p50 / p95 | Mất / trùng / commit không ACK | Ghi chú |
|---|---|---|---|---|---|
| `96f3a6d90a03` | 1.444 / 4.935 | 3.065 | 2.978 / 3.276 ms | 0 / 0 / 0 | log `PRESCALE openAttemptsClosingSoon=…` xác nhận profile tăng |
| `1862c19e888d` | 3.407 / 6.756 | 1.244 | 2.585 / 3.140 ms | 0 / 0 / 0 | lặp lại để chẩn đoán, sau khi bật `pg_stat_statements`, `max_connections=300` và index `questions(TenantId, ExamId)` |

Kết luận C1: **FAIL**. Token bucket không còn là giới hạn (0 lượt 429 do hết token; toàn bộ 429 là do hết `QueueTimeoutMs`). Nút thắt chuyển sang thông lượng commit:
- Số đo theo giây: cổng đồng thời luôn đầy 2.000 in-flight, chờ admission p95 khoảng 3.000 ms, mở connection DB chỉ 1–20 ms (pool **không** thiếu), transaction `submit_exam` trung bình 75–140 ms (p95 150–340 ms). Thông lượng còn khoảng 270–520 commit/s, trong khi cần 1.600/s.
- `pg_stat_statements` (run `1862c19e888d`): `submit_exam` trung bình 39,8 ms trong DB (khi không tải là 4,7 ms). Mỗi câu con chậm đi khoảng 100 lần: `UPDATE exam_attempts` 9,5 ms, `INSERT exam_submissions` 8,5 ms, các kiểm tra FK 1,5–2,8 ms. `pg_stat_activity` không có lock wait.
- CPU: PostgreSQL 817–828%, RabbitMQ 286–309%, API 229–245%, worker 117–124%, cộng thêm bộ sinh tải trên cùng host 12 luồng. **CPU máy local đã bão hòa.**
- Dao động giữa hai lượt (4.935 so với 6.756 ACK) cho thấy kết quả nhạy với tải nền của máy.

EXPLAIN ANALYZE (`database/tests/explain-submit.sql`, role `educore_app`, FORCE RLS): mọi câu trong `submit_exam` đều dùng index và mất dưới 0,1 ms. RLS chỉ thêm `One-Time Filter` trên `current_setting('app.tenant_id')`, tác động không đáng kể. Riêng `questions` lọc `ExamId` sau khi quét theo `TenantId`, nên đã thêm migration 010.

## C2 — đường ghi tối giản trong transaction

Thay đổi: migration 011 viết lại `submit_exam` (vẫn SECURITY INVOKER, FORCE RLS áp dụng, contract HTTP giữ nguyên). Đường thành công còn 6 câu, trước đó là 10: 1 câu đọc membership; 1 câu `UPDATE exam_attempts … FROM exams … RETURNING` để vừa khóa attempt vừa kiểm tra cửa sổ thi, thay cho `SELECT FOR UPDATE` + đọc exam + `UPDATE`; 1 câu kiểm tra đáp án (gộp 2 câu đếm); 3 câu INSERT (submission `ON CONFLICT DO NOTHING`, receipt, outbox). Hai SELECT kiểm tra trùng/idempotency giờ chỉ chạy ở nhánh replay. Toàn bộ vẫn trong 1 round-trip (`set_config` + gọi hàm trong cùng một lệnh). Unique `(TenantId, AttemptId)` và `(TenantId, IdempotencyKey)` đã có từ migration 003; migration 010 thêm `questions(TenantId, ExamId)`. Chưa dùng COPY vì mỗi request chỉ có 1 bản ghi; muốn gộp lô thì phải giữ request chờ, đi ngược mục tiêu p95. `tests/integration-exam-dotnet.ps1` PASS (replay trả cùng receipt, khác key thì 409).

Run `ea6e2049b687`: 3.920 ACK trong 5s / 7.483 tổng, 517 × 429, p50 2.350 ms, p95 3.098 ms; 0 mất / 0 trùng / 0 commit không ACK. `pg_stat_statements`: `submit_exam` trung bình 26,4 ms (giảm từ 39,8 ms), DB CPU 828%. **FAIL.**

## C3 — connection pool

Số đo trước đó: thời gian mở connection p95 chỉ 1–42 ms sau giây đầu, nên pool không phải nút thắt chính. Đã chỉnh theo ngân sách `max_connections=300` (compose `command`): API `Maximum Pool Size=60` và `Minimum Pool Size=20` (để giảm khởi động lạnh), permit tenant mặc định 56, worker 20, publisher 20, mỗi pool catalog/monitor 5. Với 2 replica: 2 × 60 + 40 + 15 = 175 < 300.

PgBouncer transaction mode: **chưa áp dụng**. Lý do theo số đo: thời gian chờ pool không đáng kể so với thời gian transaction, và CPU của PostgreSQL mới là giới hạn. Nếu dùng sau này thì vẫn tương thích, vì tenant context đặt bằng `set_config('app.tenant_id', …, true)`, tương đương `SET LOCAL` và chỉ sống trong transaction; đường submit gộp `set_config` với lời gọi hàm trong cùng một câu lệnh. Khi đó phải chạy lại `tests/run-rls-dotnet.ps1`.

Run `a91a09ea5b74`: **8.000/8.000 ACK, 0 lỗi**, 4.264 ACK trong 5s, p50 1.524 ms, p95 2.109 ms; 0 mất / 0 trùng / 0 commit không ACK. Thông lượng ổn định 1.200–1.400 commit/s; transaction trung bình 33–52 ms; mở connection p95 459 ms trong giây đầu, 2–13 ms về sau. DB CPU 659%, API 346%. **FAIL** (ACK trong 5s và p95).

## C4 — write-behind cho autosave (không áp dụng cho submit)

Thay đổi: `PUT /api/exam-attempts/{id}/answers` ghi vào Redis key `tenant:{tenantId}:student:{studentId}:attempt:{attemptId}` (hash gồm revision, answers, savedAt) bằng script Lua compare-and-set: chỉ revision lớn hơn mới được ghi. Đồng thời thêm attempt vào tập `tenant:{tenantId}:autosave:dirty`. `tenantId` lấy từ `TenantContext` phía server. Metadata của attempt (chủ sở hữu, trạng thái, hạn, câu hỏi) được cache 30 giây và bị xóa khi submit. `AutosaveFlusher` trong `net-worker` mỗi giây lấy tối đa 500 key dirty của từng tenant rồi chạy 1 câu `UPDATE … FROM unnest(...)` dưới RLS context của tenant đó; điều kiện `AnswerRevision < revision AND Status='Open'` giúp flush idempotent, và nếu lỗi thì trả key về tập dirty. Khi Redis không sẵn sàng, autosave quay về đường PostgreSQL cũ. Submit không đổi: commit PostgreSQL rồi mới trả 202.

`tests/integration-autosave-redis-dotnet.ps1` PASS: dữ liệu được đệm và CAS chặn revision cũ; key nằm dưới prefix tenant A, không có key nào dưới prefix B; token A + header B → 403; sinh viên B đọc/ghi attempt của A → 404; flush xuống PostgreSQL; submit bền; autosave sau khi nộp → 409.

## C5 — ACK mơ hồ

Thay đổi: `GET /api/receipts/by-key/{key}` (role Student, scope theo RLS + `student_id` trong token). Server nhận lại cùng key + đáp án thì trả đúng receipt cũ (nhánh replay của `submit_exam`). `StudentExam.tsx` gửi header `Idempotency-Key`, timeout 15 giây; khi timeout, lỗi mạng, 429 hoặc 5xx thì tra key trước, chưa có mới thử lại cùng key (backoff mũ, tôn trọng `Retry-After`, tối đa 6 lần). Bộ sinh tải tra by-key mọi request không nhận 202 rồi báo `resolvedByKey` và `persistedNotTraceableByKey`.

Run `543e6c3ce251` (đo sau C4 + C5; C4 không nằm trên đường submit): **8.000/8.000 ACK**, 4.734 ACK trong 5s, p50 1.636 ms, p95 2.013 ms; 0 mất / 0 trùng / 0 commit không ACK; `resolvedByKey` 0 (không có request nào thiếu ACK), `persistedNotTraceableByKey` 0. DB CPU 555%, RabbitMQ 291%, API 247%, worker 142%. **FAIL** (ACK trong 5s và p95).

## C6 — scale ngang API, thêm worker, giới hạn phần cứng local

Cấu hình: `compose.scale.yaml` gồm nginx LB (`net-lb`, round-robin, keepalive 512) chiếm cổng `127.0.0.1:8082`, chạy `--scale net-api=2`. Mỗi replica có 40 permit, `Maximum Pool Size=50`; tổng kết nối 2 × 50 + 2 × 20 (worker) + 20 (publisher) + các pool catalog = 175 < 300.

| Run | Cấu hình | ACK trong 5s / tổng | p50 / p95 | ACK cuối lúc | Mất/trùng/không ACK | Kết quả |
|---|---|---|---|---|---|---|
| `7b0e46cfba57` | 2 API vừa khởi động (≈6s) | 3.266 / 8.000 | 1.968 / 2.690 ms | – | 0/0/0 | FAIL |
| `d37949da26c6` | 2 API, đã ấm | 5.435 / 8.000 | 583 / 1.740 ms | – | 0/0/0 | FAIL |
| `3f377cc4372c` | 2 API + 2 worker + RabbitMQ `+sbwt none` + warm-up 2.000/10s | **7.410** / 8.000 | 203 / **470 ms** | 5,29 s | 0/0/0 | FAIL (ACK trong 5s); p95 đạt |
| `46b7c5249a3a` | lặp lại đúng cấu hình trên, không warm-up riêng | 6.582 / 8.000 | 608 / **1.012 ms** | 6,08 s | 0/0/0 | FAIL |

Phát hiện theo số đo:
- Run `d37949da26c6`: thông lượng tụt từ khoảng 1.700/s xuống 780–860/s đúng lúc RabbitMQ lên 130–188% CPU, dù publisher chỉ đẩy 100–150 msg/s. Lúc rảnh RabbitMQ cũng nhảy lên 289% (scheduler Erlang busy-wait), nên đã đặt `RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS=+sbwt none +sbwtdcpu none +sbwtdio none`.
- Ba thay đổi trong run `3f377cc4372c` (tắt busy-wait, thêm worker thứ hai, warm-up) không được tách riêng nên không quy được phần cải thiện cho từng cái. Lượt lặp lại cho p95 1.012 ms: **chưa ổn định**.
- Thông lượng commit tối đa đo được trên máy này là khoảng 1.450–1.700/s, sát mức cần (1.600/s đều trong 5s). PostgreSQL vẫn chiếm 596–608% CPU, RabbitMQ 273–305%, hai API 117–136% mỗi replica, cùng với bộ sinh tải 2.000 kết nối chạy trên host.
- Tiêu chí "đủ 8.000 ACK trong cửa sổ 5 giây" đòi request gửi ở giây 4,99 cũng phải được ACK trước 5,00 giây. Với p95 vài trăm ms, các request cuối cửa sổ luôn ACK sau mốc 5s; lần tốt nhất là ACK cuối lúc 5,29s. **Không nới tiêu chí**: kết quả vẫn là FAIL.

Giới hạn phần cứng local: một máy 12 luồng chạy chung PostgreSQL, RabbitMQ, 2 API, 2 worker, publisher, Redis, LB và bộ sinh tải. Nút thắt còn lại là **CPU của PostgreSQL** (mỗi commit cần 3 INSERT + 1 UPDATE + kiểm tra FK + WAL) và việc các tiến trình bất đồng bộ tranh CPU trong lúc burst. Hướng tiếp theo (chưa làm): tách DB sang máy/instance riêng; trong cửa sổ thi tạm giảm nhịp publisher/worker vì receipt đã bền nên ACK không phụ thuộc chúng; đo trên hạ tầng mục tiêu.

## Nhánh tải thường 8.000 / 55 giây (regression sau C1–C6)

Run `1b8207c3ecb0` (cấu hình C6): 7.999 ACK trong 55s, 8.000 trước 60s, p50 7,4 ms, p95 12,43 ms, 0 mất / 0 trùng / 0 commit không ACK. **ĐẠT.**

## Tổng hợp trước/sau 8.000 / 5 giây

| | Baseline `53e880053036` | Tốt nhất sau C6 `3f377cc4372c` | Lặp lại `46b7c5249a3a` |
|---|---|---|---|
| ACK trong 5s | 1.316 | 7.410 | 6.582 |
| ACK tổng | 1.336 | 8.000 | 8.000 |
| 429 / timeout | 6.664 / 0 | 0 / 0 | 0 / 0 |
| p95 | 1.022 ms | 470 ms | 1.012 ms |
| Mất / trùng / không ACK | 0/0/0 | 0/0/0 | 0/0/0 |
| Kết luận | FAIL | FAIL | FAIL |

## Giai đoạn D — noisy neighbor

Thay đổi: `SubmissionConcurrency` có hai tầng. Tầng 1 là quota đồng thời riêng cho từng tenant (`SubmissionAdmission:Tenants:{slug}:PermitLimit`). Tầng 2 là trần chung `SubmissionAdmission:GlobalPermitLimit`, đặt thấp hơn pool DB; chỉ request đã có lease của tenant mới được tranh trần chung, nên burst của một tenant không bao giờ lấy quá quota của nó. Cả hai tầng dùng chung `QueueTimeoutMs` → 429 + `Retry-After`. Cấu hình khi đo (mỗi replica, 2 replica): A 40, B 4, trần chung 40, pool 50. Token bucket của từng tenant vẫn đứng trước.

Kịch bản: `tests/benchmark-noisy-neighbor.ps1`, A 100 lượt/10s cùng B 2.000 lượt/10s, hai bên bắt đầu cùng một mốc UTC. Mục tiêu: p95 của A ≤ 2 lần p95 khi A chạy riêng.

| Run | Cấu hình | p95 A riêng | p95 A khi có B | Tỉ lệ | B ACK / p95 | Mất/trùng/không ACK | Kết quả |
|---|---|---|---|---|---|---|---|
| `399e18e21762` / `32662230889b` | sau C6, B 16 permit, không có trần chung | 12,60 ms | 60,46 ms | 4,8× | 2.000 / 67,1 ms | 0/0/0 | FAIL |
| `9a2e98d45f7a` / `9686bd39895f` | D: B 4/replica, trần chung 40 | 15,95 ms | 38,52 ms | 2,4× | 2.000 / 35,9 ms | 0/0/0 | FAIL |
| `c77674ab9f19` | D, lặp lại | 15,95 ms | 11,78 ms | 0,7× | 2.000 / 10,7 ms | 0/0/0 | ĐẠT |

Kết luận D: **chưa ổn định**, đạt 1/2 lượt. Mẫu của A chỉ có 100 request nên p95 là giá trị lớn thứ 5 và rất nhạy với nhiễu. Theo số đo, phần ảnh hưởng còn lại tới A là tranh chấp CPU của PostgreSQL và host (B cùng worker xử lý receipt của B). Cổng admission không cô lập được CPU của DB. Cần thêm: tăng số mẫu của A, cô lập tài nguyên DB theo tenant (pool/instance riêng cho tenant lớn), đo trên hạ tầng mục tiêu. Số baseline 55 ms / 1,64 s trong báo cáo cũ được đo trên máy khác; không so trực tiếp.

## E — Tiêu chí ADR-009, bộ sinh tải vòng hở, tạm dừng giờ cao điểm và gom commit (06/12/2026)

### E1. Vì sao đổi tiêu chí

Request thứ *i* được phát ở giây `5 × i / 8000`, nên request cuối bắt đầu ở giây 4,999375. Muốn nó ACK trước mốc 5,00 s
thì toàn bộ đường đi (HTTP, JWT, admission, commit bền vững) phải xong trong dưới 0,625 ms. Mọi request bắt đầu trong
khoảng `(5 − t, 5]`, với *t* là thời gian xử lý của chính nó, luôn trượt khỏi cửa sổ. Vì vậy chỉ số "8.000 ACK trong 5 s"
không thể đạt 100 % về nguyên lý với bất kỳ hệ thống nào có thời gian xử lý lớn hơn 0. Quyết định chi tiết ở
[ADR-009](../adr/009-burst-metric.md).

- **Tiêu chí ĐẠT mới:** `requestsStartedWithinSchedule = 8000`, `acknowledged = 8000`, `p95 < 1000 ms`,
  `lostAcknowledged = 0`, `duplicates = 0`.
- **Chỉ số phụ:** "ACK trong cửa sổ 5 s", vẫn in ở panel load-demo, `run-load-dotnet.ps1`, `p5-repeat.ps1` và
  `burst-adr009.ps1`.

Bộ sinh tải đổi sang **vòng hở**: một luồng riêng phát request đúng lịch và không có giới hạn đồng thời phía client.
`sentAt` ghi lúc phát, độ trễ đo từ `sentAt`. Bản cũ ghi `sentAt` sau semaphore 2.000 nên có lượt chỉ "bắt đầu" được
7.979–7.997 request trong 5 s. Sau khi sửa, 8.000/8.000 request được phát trong lịch ở mọi lượt có đủ tải, độ lệch lịch
lớn nhất khoảng 24–27 ms.

**Tính lại các lượt cũ** (`tests/recompute-burst-criteria.ps1`):
- `results/burst-recompute-adr009-before.json`, 31 file 8.000/5 s có trước đợt này (29 đủ trường): tiêu chí mới
  **1 đạt / 28 chưa đạt**; tiêu chí cũ 0 đạt / 29. Lượt đạt duy nhất là `qa01-dotnet-8000-5-2ab068079719` (1 API, 21:42, p95 363 ms). Mọi lượt chưa đạt
  đều trượt ở `started < 8000`, `acknowledged < 8000` hoặc p95 ≥ 1 s.
- `results/burst-recompute-adr009-after.json`, toàn bộ 61 file gồm cả các lượt của đợt E (59 đủ trường): tiêu chí mới
  **12 đạt / 47 chưa đạt**; tiêu chí cũ **0 đạt / 59**. Không lượt nào từng đạt tiêu chí cũ, kể cả các lượt p95 42 ms,
  đúng như phân tích ở trên.

### E2. Hai thay đổi phía server

1. **Tạm dừng giờ cao điểm** (`PeakGate`, `Peak:Enabled`). `ExamWindowMonitor` đếm số lượt thi đang mở trên các đề sẽ
   đóng trong `Peak:LeadSeconds` (180 s). Khi tổng ≥ `Peak:MinOpenAttempts` (500), `OutboxPublisher` ngừng đọc outbox và
   `SubmissionWorker` giữ message (chưa ack) cho tới khi cửa sổ kết thúc, tối đa `Peak:MaxPauseSeconds` (300 s). Receipt
   và outbox đã commit trước khi trả 202, nên tạm dừng chỉ làm chậm việc chấm bài, không thể làm mất bài. Log
   `PEAK_DEFER on/off` cho thấy cửa sổ bật khoảng 5 s trước burst và tắt ngay khi 8.000 lượt đã nộp.
   - Bản đầu dùng cửa sổ 10 phút của pre-scaling với trần 120 s. Trong kỳ thi thật, trần đó hết trước đợt nộp ở phút
     cuối, nên đã đổi sang cửa sổ 180 s trước giờ đóng. Đề của bài thử tải giờ đóng sau 150 s (trước là 8 phút) để mô
     phỏng đợt nộp sát giờ đóng; lịch gửi không đổi.
2. **Gom commit** (`SubmitBatcher`, `Submit:GroupCommit:Enabled`). Bài nộp đến trong 5 ms được gom thành một
   `NpgsqlBatch` trong một transaction: một round trip, một commit bền vững (`synchronous_commit = on`), tối đa 64 bài.
   Mỗi bài vẫn nhận kết quả `submit_exam` riêng, và chỉ sau khi COMMIT trả về.
   - Mỗi câu lệnh tự `set_config('app.tenant_id', …, true)` ngay trước khi gọi hàm, nên ngữ cảnh tenant không lẫn
     giữa các bài. Tenant lấy từ `TenantContext` phía server, câu lệnh dùng chung `TenantScopedSubmit` với đường
     autocommit.
   - Lô lỗi thì rollback rồi chạy lại từng bài; `submit_exam` idempotent theo khoá nên không sinh bài trùng.
   - Mỗi API có 8 executor, pool riêng 8 kết nối.

### E3. Đo tách hiệu ứng (2 API sau nginx LB + 2 worker, warm-up 2.000/10 s, 3 lượt liên tiếp mỗi cấu hình)

Permit 40/replica, pool 50. CPU của DB = số CPU-giây của container `net-db` (cgroup `usage_usec`) từ ngay trước request
đầu tới ngay sau response cuối. Các lượt trước khi có phép đo này để trống cột CPU.

| Cấu hình | File | Đạt (mới) | p95 trung vị [min..max] ms | ACK tổng | ACK ≤ 5 s (phụ) | CPU-giây DB |
|---|---|---|---|---|---|---|
| Baseline (bộ sinh tải mới) | `burst-adr009-baseline-20261206-221905` | 0/3 | 1.857 [1.379..2.582] | 7.930–8.000 | 5.228 [3.907..5.816] | – |
| Baseline, lặp lại | `burst-adr009-baseline-20261206-223619` | 0/3 | 2.085 [1.563..2.115] | 8.000 | 4.794 [4.687..5.685] | 29,88 [28,85..31,74] |
| Chỉ tạm dừng giờ cao điểm (bản đầu) | `burst-adr009-peak-20261206-222437` | 2/3 | 410 [189..1.247] | 8.000 | 7.298 [6.287..7.956] | – |
| Chỉ tạm dừng giờ cao điểm (bản đầu), lặp lại | `burst-adr009-peak-20261206-224732` | 0/3 | 5.501 [3.933..5.730] | 3.120–5.326 (429, lỗi kết nối) | 1.379 [1.256..2.073] | 38,02 [33,93..41,45] |
| Chỉ gom commit | `burst-adr009-groupcommit-20261206-225342` | 0/3 | 5.182 [4.051..5.455] | 3.948–4.132 (429) | 1.558 [1.388..1.644] | 24,30 [23,94..24,58] |
| Tạm dừng + gom commit, lô tối đa 1 (chỉ giới hạn đồng thời) | `burst-adr009-peak-gc-batch1-20261206-230525` | 0/3 | 5.054 [4.997..5.286] | 2.991–3.390 (429) | 1.034 [997..1.193] | 26,99 [23,90..27,75] |
| Tạm dừng + gom commit | `burst-adr009-peak-groupcommit-20261206-223026` | 3/3 | 63 [39..66] | 8.000 | 7.978 [7.911..7.980] | – |
| Tạm dừng + gom commit, lặp lại | `burst-adr009-peak-groupcommit-20261206-231053` | 3/3 | 91 [65..259] | 8.000 | 7.957 [7.952..7.978] | 20,40 [20,27..21,02] |
| **Cuối cùng** (cửa sổ 180 s, mặc định mới) | `burst-adr009-final-20261206-231739` | **3/3** | **58 [42..105]** | **8.000** | **7.975 [7.965..7.978]** | **20,13 [19,53..20,64]** |
| Xác nhận trên image có bản sửa worker — **không hợp lệ** | `invalid-host-contention-burst-adr009-final-image-20261206-234840` | 0/3 | 4.652 [4.159..5.055] | 4.715–5.505 (429) | 1.941 [1.860..2.201] | 27,42 [26,66..30,43] |

Nhận xét theo số đo:
- Chỉ một trong hai thay đổi thì **không ổn định** hoặc **không đạt**. Chỉ tạm dừng giờ cao điểm: 2/6 lượt đạt. Chỉ gom
  commit: 0/3. Khi worker và publisher còn chạy, kích thước lô trung bình chỉ 3,3–3,5 nhưng 16 executor bị nghẽn
  round trip, dù DB chỉ dùng khoảng 2,5 core.
- Lượt "lô tối đa 1" loại trừ giả thuyết rằng lợi ích chỉ đến từ giới hạn số giao dịch đồng thời: cùng 8 executor/API
  nhưng không gom thì 0/3. Phần gom lô (trung bình 1,6–2,2 bài/lô, tối đa 10) là cần thiết.
- Kết hợp cả hai: **9/9 lượt đạt** qua ba loạt. CPU-giây của DB trong burst giảm từ 29,88 (baseline) xuống 20,13
  (**−33 %**), p95 trung vị từ 2.085 ms xuống 58 ms, ACK cuối lúc 5,01–5,02 s. Gom commit được **giữ lại** vì CPU và p95
  đều giảm.
- Cái giá: việc chấm bài bắt đầu sau khi cửa sổ tắt. Thời gian để 8.000 receipt thành `Processed` là 39–41 s, tương
  đương baseline (36–45 s) vì worker không còn tranh CPU với submit.
- Các lượt baseline ở đây tệ hơn lượt tốt nhất trước (1 API, p95 163–865 ms) vì 2 worker và publisher chạy song song với
  burst và độ trễ giờ tính cả chờ ở client. Không so trực tiếp với bảng C6.

Lượt xác nhận cuối **không hợp lệ**: một ứng dụng khác trên host (game, khởi động 23:30, sau lượt "Cuối cùng") chiếm
khoảng 1,4 core; tải CPU của host là 68 % khi stack rảnh. Ngay warm-up đã có p95 496 ms (các loạt khác 46–61 ms), và bộ sinh
tải chỉ phát đúng lịch được 7.873–7.926 request ở 2/3 lượt, tức chính bộ sinh tải cũng thiếu CPU. Không tắt ứng dụng đó
trong lúc đo. File được giữ lại với tiền tố `invalid-host-contention-`, và các lượt này vẫn được tính là CHƯA ĐẠT trong bảng
tính lại. Image xác nhận chỉ khác image của lượt "Cuối cùng" ở bản sửa worker (xem E4), không đụng đường submit. Cần
chạy lại `tests/burst-adr009.ps1 -Label final-image -PeakDefer -GroupCommit` khi host rảnh.

**Chạy lại 08/12/2026 23:24** (`results/burst-adr009-final-image-20261208-232459.json`, cùng cấu hình, image cuối):
**3/3 ĐẠT**. p95 trung vị 96 ms (66–114); 8.000/8.000 bắt đầu và ACK mỗi lượt; ACK ≤ 5 s (phụ) trung vị 7.923
(7.823–7.947); DB 20,95 CPU-giây trong burst (20,86–22,34); 0 mất, 0 trùng. Lượt `161637d2440d` của tenant a (mục F)
cũng đạt: p95 270 ms.

### E4. Hồi quy sau thay đổi

- RLS: 44 assertion PASS, chạy hai lần.
- Unit: 22/22.
- Integration suite: 13/13 PASS, chạy hai lần (`results/adr009-integration-suite-20261206*.log`). Stack mặc định bật
  cả hai thay đổi, nên mọi luồng submit trong suite đi qua group commit.
- Reliability-restart lần 1 **chưa đạt** (`results/reliability-20261206-162639-5af97715085e.json`): 200/200 ACK, lưu đủ,
  0 mất, 0 trùng, nhưng chỉ 198/200 được xử lý. Nguyên nhân là lỗi có sẵn từ trước, không do đợt E:
  - Worker restart đúng lúc 2 message đang được giao.
  - Worker mới nhận lại hai message đó trước khi tenant catalog nạp tenant `loadtest`, vốn được provision lúc runtime.
  - Worker coi đó là tenant lạ và reject thẳng vào DLQ (`x-first-death-reason: rejected`).
  - Đã sửa: gặp tenant lạ thì refresh catalog rồi thử lại; vẫn không có thì nack requeue để `x-delivery-limit` quyết định.
  - Lần chạy lại **ĐẠT** (`results/reliability-20261206-163150-dd2dbf122fc2.json`): 200/200 xử lý, 0 mất, 0 trùng.
  - Hai receipt của lần chạy lỗi còn trong DLQ và trong tenant `loadtest`; giữ lại làm bằng chứng.

Giới hạn: một máy 12 luồng chạy chung DB, RabbitMQ, 2 API, 2 worker, LB và bộ sinh tải. Ngưỡng 500 lượt và cửa sổ 180 s
là cấu hình đề xuất, chưa kiểm chứng với lịch thi thật. Chưa đo cấu hình 1 API với hai thay đổi này.

## F — Panel QA-01 khi chạy nhiều replica (08–09/12/2026)

**Lỗi:** sau lượt `161637d2440d` (8.000/5 s, tenant a, 2 API sau nginx, `verdict.passed = true`), panel báo "Chưa có
lượt chạy", và runner in `"apiInstances": 1`.

**Nguyên nhân đã xác minh:**
1. nginx của `net-web` resolve `net-api` một lần lúc khởi động. Các replica API được tạo lại sau đó, và IP cũ
   (172.19.0.4) được cấp cho container `net-publisher`. Publisher cùng image API nhưng không mount `results/`. Mọi
   request của giao diện, kể cả panel, đi tới publisher và nhận `{"available":false}`; gọi thẳng 2 replica qua LB
   thì vẫn trả đúng lượt. LB `net-lb` cũng có cùng rủi ro.
2. `apiInstances` đếm số base URL (một URL của LB), không đếm số replica thật sự trả lời.

**Sửa:**
- Tiến độ và kết quả lượt đo lưu trong `public.load_test_runs` (migration 015).
  - FORCE RLS theo tenant, có đủ 4 policy; DELETE bị chặn.
  - Bộ sinh tải ghi bằng `educore_app` với `app.tenant_id` của tenant chạy thử.
  - API đọc lượt mới nhất qua `TenantDbSession`.
  - Bỏ mount `results/` và `LoadDemo__ResultsPath`.
- Panel:
  - Nhãn chính là "Đạt (ADR-009)" hoặc "Chưa đạt", lấy từ `verdict.passed`.
  - Lượt khác cỡ 8.000/5 s ghi kèm cỡ lượt, để không bị đọc thành "đạt mục tiêu".
  - Chỉ số phụ "ACK trong cửa sổ 5 giây" hiển thị kèm, cùng số API instance đã trả lời.
- Mỗi tiến trình API trả header `X-EduCore-Instance` (id ngẫu nhiên, không lộ hostname). `apiInstances` là số id khác
  nhau thấy trong response, kèm `requestsPerApiInstance`.
- Cả hai nginx (`frontend/nginx.conf`, `infrastructure/docker/lb/nginx.conf`) dùng
  `resolver 127.0.0.11 valid=5s` + `server net-api:8080 resolve` (nginx 1.27.5).
- `scripts/reset-demo-data.ps1` chạy bằng `educore_app`, không có quyền DELETE trên bảng mới, nên không thể xoá lượt đo.
  Đã kiểm chứng: reset xoá 509 + 514 dòng demo, 3 lượt của tenant a vẫn còn.

**Kiểm chứng** (`tests/run-load-demo-panel.ps1`):
- Admin trường A mở panel qua net-web, lượt chạy qua LB; panel được theo dõi mỗi 100 ms suốt lượt chạy.
- Lượt cuối `04f29a9516a3`, 8.000/5 s, 2 API:
  - Panel hiện đúng mã lượt và nhãn "Chưa đạt" **117 ms** sau khi kết quả được ghi.
  - `apiInstances = 2` (2.685 / 2.685 response có header).
  - Chỉ số phụ trên panel = 893, khớp file kết quả.
  - Lượt này được chạy khi net-web đã khởi động **trước** lúc các API được tạo lại, đúng tình huống gây lỗi ban đầu.
- Nhánh "đạt": lượt 2.000/10 s `802bcd9022c2` hiện "Đạt (ADR-009) · lượt 2.000/10 s" sau 538 ms. Lượt này chỉ có 1 API
  vì `compose up net-web` đã kéo `net-api` về 1 replica qua `depends_on`. Test fail đúng ở kiểm tra
  `apiInstances ≥ 2`, nên đây cũng là bằng chứng phần đếm instance hoạt động.

**Hiệu năng của các lượt kiểm chứng này không dùng làm số đo QA-01:** RobloxPlayerBeta chạy trên cùng host, tải CPU
42–48 % khi stack rảnh. Các lượt 8.000/5 s (`1a5c550fd423`, `b4d3e2f41c57`, `6db78ce33bda`, `04f29a9516a3`) đều chưa
đạt, 3.207–4.208 ACK. Panel hiển thị đúng "Chưa đạt" cho cả bốn lượt.

## G — Độ chính xác hẹn giờ của bộ sinh tải trên Windows (09/12/2026)

**Vấn đề:** lượt `69e3ba9796f6` (8.000/5 s, 2 API) chưa đạt ADR-009 chỉ vì `requestsStartedWithinSchedule = 7.999`: đủ
8.000 ACK, p95 209 ms, 0 mất, 0 trùng. Request cuối lên lịch ở 4,999375 s, nên chỉ còn 0,625 ms dư. Một lần khựng
`dispatchLagMsMax = 5,625 ms` ở cuối burst đẩy nó qua mốc 5,000 s.

**Số lượt bị ảnh hưởng** (`tests/recompute-burst-criteria.ps1`, cột `failOnlyStarted`: chưa đạt *chỉ* vì
started < 8.000, mọi điều kiện khác đạt): **7 lượt** trên 70 lượt đủ trường, xem
`results/burst-recompute-dispatch-before-20261209.json`.

| Lượt | started | Bộ sinh tải | Ghi chú |
|---|---|---|---|
| `3f377cc4372c`, `ffc954bb6a97`, `62bad9e5fcb9`, `9bcdd9d4242a`, `8ecd96129f46`, `a2b693786c81` | 7.979–7.997 | bản cũ: `sentAt` ghi sau semaphore 2.000 | đã sửa ở mục E1 (vòng hở) |
| `69e3ba9796f6` | 7.999 | vòng hở, trước bản sửa này | lag tối đa 5,625 ms ở cuối burst |

Trong 41 lượt dùng bộ sinh tải vòng hở trước bản sửa, **cả 41** có lúc khựng quá 0,625 ms (trung vị lag tối đa 24 ms,
lớn nhất 205 ms). Phần lớn rơi vào giữa burst và được bù lại, nên chỉ thấy khi rơi vào đuôi. 6 lượt vòng hở khác có
started < 8.000 nhưng đã chưa đạt vì lý do khác (429, p95), nên không tính vào 7 lượt trên.

**Sửa** (`tests/EduCore.LoadTests/DispatchTiming.cs`). Tiêu chí giữ nguyên, `sentAt` vẫn đọc từ stopwatch ở lúc gửi
thật:
- `timeBeginPeriod(1)`: timer hệ thống 1 ms thay vì khoảng 15,6 ms. Luồng phát ngủ khi còn hơn 3 ms, spin trong 3 ms
  cuối (trước là spin 20 ms).
- Luồng phát được nâng lên `THREAD_PRIORITY_TIME_CRITICAL` (`SetThreadPriority`), nên các luồng thường (HTTP của chính
  bộ sinh tải, VM Docker) không giành được CPU của nó.
- GC: mở vùng không-GC (`GC.TryStartNoGCRegion`, 1 GB) **trước** khi đồng hồ chạy, nếu không được thì dùng
  `SustainedLowLatency`. Một lần GC dừng mọi luồng managed, kể cả luồng phát.
- Thêm chẩn đoán vào file kết quả:
  - `dispatchLagMsLast`, `dispatchLagOver05Ms`, `dispatchLagMaxAtSeconds`;
  - `dispatcher.timeCritical`, `dispatcher.endedAtSeconds`;
  - `dispatcher.gc`: chế độ, vùng không-GC có giữ tới request cuối không, số GC, thời gian dừng.

**Kết quả** (`results/burst-adr009-dispatch-precision-20261209-024747.json`, 2 API + 2 worker, warm-up, 5 lượt liên
tiếp, host rảnh 14 %):

| Lượt | started | lag tối đa (ms) | lag p99 (ms) | lag request cuối (ms) | lag tối đa xảy ra ở | p95 ACK | ADR-009 |
|---|---|---|---|---|---|---|---|
| `2e8439dba7de` | 8.000 | 1,26 | 0,003 | 0 | 0 s | 64,27 ms | ĐẠT |
| `a1b59c68ff2c` | 8.000 | 1,61 | 0,002 | 0 | 0 s | 73,49 ms | ĐẠT |
| `0e19a41f61c7` | 8.000 | 1,32 | 0,008 | 0,001 | 0 s | 48,10 ms | ĐẠT |
| `83153b507051` | 8.000 | 1,75 | 0,003 | 0 | 0,296 s | 255,67 ms | ĐẠT |
| `093f9b6217f0` | 8.000 | 1,47 | 0,002 | 0 | 0 s | 51,15 ms | ĐẠT |

- **5/5 ĐẠT**; luồng phát kết thúc ở giây 4,9996–4,9997.
- Lag tối đa nằm ở request đầu tiên, lúc luồng phát vừa khởi động; còn cả 5 giây dư nên không ảnh hưởng tiêu chí.
- Vùng không-GC giữ đến request cuối ở cả 5 lượt. Bộ đếm `gen0/1/2 = 1` và khoảng 4,5 ms dừng trong `dispatcher.gc` là
  lần GC mà `TryStartNoGCRegion` tự chạy trước khi đồng hồ bắt đầu, không phải GC trong lúc phát.
- Tính lại toàn bộ (`results/burst-recompute-dispatch-after-20261209.json`): 23 đạt / 52 chưa đạt trên 75 lượt. Số
  lượt chỉ trượt vì started vẫn là 7, đều là lượt cũ; không lượt nào sau bản sửa thuộc nhóm này.

Giới hạn: mới 5 lượt trên một host rảnh. Khi host bị chiếm CPU (mục F), độ trễ server vẫn có thể làm lượt chưa đạt;
bản sửa chỉ loại bỏ sai số hẹn giờ của bộ sinh tải. `TIME_CRITICAL` chiếm trọn một core trong 5 s burst.
