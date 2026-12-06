# ADR-009: Tiêu chí ĐẠT cho kịch bản burst 8.000 bài nộp / 5 giây

**Trạng thái:** Đã áp dụng ngày 06/12/2026. Nhóm cần xác nhận lại khi review.
**Thay cho:** tiêu chí "8.000 ACK trong cửa sổ 5 giây" trong `docs/perf-log.md` (QA-01, các lượt từ 05/12/2026).

## Bối cảnh

Tiêu chí cũ: đủ 8.000 request nhận HTTP 202 **trước mốc 5,00 giây** tính từ lúc bắt đầu, p95 < 1 s, không mất, không trùng.

Bộ sinh tải phát request thứ *i* tại thời điểm `5 × i / 8000` giây. Request cuối (i = 7.999) bắt đầu ở giây 4,999375. Muốn nó
được ACK trước mốc 5,00 s thì thời gian xử lý phải dưới 0,625 ms, kể cả mạng, TLS/HTTP, xác thực JWT, admission và một
commit PostgreSQL bền vững (`synchronous_commit = on`, fsync WAL). Tổng quát hơn: mọi request bắt đầu trong khoảng
`(5 − t, 5]` với *t* là thời gian xử lý của nó đều trượt khỏi cửa sổ. Với độ trễ trung bình *d* và tốc độ đến 1.600 req/s,
khoảng `1.600 × d` request luôn rơi ra ngoài: *d* = 100 ms đã là khoảng 160 request. Vì vậy tiêu chí cũ **không thể đạt 100 %
về nguyên lý** với bất kỳ hệ thống nào có thời gian xử lý lớn hơn 0. Kết quả của nó chủ yếu phản ánh độ trễ ở 1–2 % request
cuối cửa sổ, không phản ánh việc hệ thống có nhận đủ 8.000 bài trong đợt cao điểm hay không. Phần độ trễ đó đã được p95 đo riêng.

Bộ sinh tải cũ còn một lỗi đo: nó ghi `sentAt` **sau khi** chờ semaphore phía client (tối đa 2.000 request đồng thời). Khi
server chậm, request bị giữ ở client và được tính là "bắt đầu muộn", nên `requestsStartedWithinSchedule` < 8.000 dù lịch
gửi không đổi. Đây là lỗi của bộ sinh tải, không phải của server, và nó cũng che phần độ trễ chờ ở client
(coordinated omission).

## Quyết định

**Tiêu chí ĐẠT (chính):** cả 5 điều kiện sau phải đúng trong cùng một lượt chạy
1. `requestsStartedWithinSchedule = 8000`: cả 8.000 request được phát trong lịch 5 giây;
2. `acknowledged = 8000`: cả 8.000 request nhận HTTP 202, không 429, không timeout, không lỗi;
3. `p95Ms < 1000`: p95 độ trễ ACK dưới 1 giây, đo **từ lúc phát** request;
4. `lostAcknowledged = 0`: mọi receipt đã ACK đều có trong PostgreSQL;
5. `duplicates = 0`: mỗi lượt thi có đúng một bài nộp.

**Chỉ số phụ (vẫn đo và hiển thị):** `acknowledgedWithinSchedule`, tức số ACK nhận được trước mốc 5 giây. Chỉ số này dùng để
so sánh giữa các lượt, không dùng để kết luận ĐẠT/CHƯA ĐẠT.

**Bộ sinh tải** (`tests/EduCore.LoadTests/Program.cs`) đổi sang mô hình vòng hở:
- Một luồng phát riêng phát request *i* đúng thời điểm, bất kể bao nhiêu request trước còn đang chờ, vì mỗi sinh viên là
  một trình duyệt độc lập. Luồng này ngủ khi còn xa, spin trong 20 ms cuối.
- Không còn giới hạn đồng thời phía client.
- `sentAt` ghi lúc phát. Độ trễ đo từ `sentAt`, nên mọi chờ đợi phía client đều tính vào độ trễ của server.
- File kết quả có thêm `dispatchLagMsP99`, `dispatchLagMsMax` (độ lệch so với lịch) và khối `verdict` ghi kết luận theo cả
  hai tiêu chí.

**Không thay đổi:** 8.000 bài, lịch 5 giây chia đều, ngưỡng p95 < 1 s, `synchronous_commit = on`, receipt commit trước khi
trả 202, không bỏ request.

## Hệ quả

- Panel load-demo (`frontend/src/LiveDashboard.tsx`), `tests/run-load-dotnet.ps1`, `tests/p5-repeat.ps1` và
  `tests/burst-adr009.ps1` in cả tiêu chí chính và chỉ số phụ.
- `tests/recompute-burst-criteria.ps1` tính lại mọi lượt cũ trong `results/`. Kết quả lưu trong
  `results/burst-recompute-adr009-before.json`, xem `docs/perf-log.md` mục E.
- Tiêu chí mới **không dễ hơn ở các điều kiện còn lại**: vẫn phải đủ 8.000 ACK, p95 < 1 s, không mất, không trùng. Độ trễ
  giờ tính cả thời gian chờ ở client, nên khắt khe hơn trước ở điểm này.
- Rủi ro: tiêu chí mới không giới hạn ACK cuối cùng đến muộn đến mức nào. p95 chỉ giới hạn 95 % request. Vì vậy báo cáo luôn
  kèm `p99Ms` và `lastAcknowledgedAtSeconds` để thấy đuôi phân phối.

## Kết quả áp dụng (06/12/2026, máy local 12 luồng)

Cấu hình 2 API + 2 worker, đã làm nóng, 3 lượt liên tiếp, có tạm dừng giờ cao điểm và gom commit: **3/3 lượt ĐẠT**
theo tiêu chí chính. p95 trung vị 58 ms (42–105 ms). Chỉ số phụ ACK ≤ 5 s trung vị 7.975/8.000 (7.965–7.978), không lượt
nào đạt 8.000, đúng như phân tích ở trên. Số liệu đầy đủ, các lượt chưa đạt và phần đo tách hiệu ứng ở `docs/perf-log.md`
mục E.
