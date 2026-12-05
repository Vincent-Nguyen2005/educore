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
