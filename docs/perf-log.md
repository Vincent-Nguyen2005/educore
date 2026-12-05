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
