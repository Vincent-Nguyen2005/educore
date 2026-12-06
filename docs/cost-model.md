# Mô hình chi phí theo tenant — EduCore (shared schema + FORCE RLS)

Ngày đo: 06/12/2026, stack Docker cục bộ (Windows, 12 luồng logic, Docker Desktop). Không phải production; số đo dùng để
so sánh tương đối giữa hai cách tổ chức tenant, không phải báo giá cloud.

Bằng chứng thô: [`results/cost-per-tenant-20261206-195453.json`](../results/cost-per-tenant-20261206-195453.json)
(lấy mẫu `docker stats` trong `results/cost-20261206-195453/`). Tái lập: `tests/cost-per-tenant.ps1`.

## 1. Cách đo

| Pha | Tenant | Dữ liệu | Tải nền |
|---|---|---|---|
| A | 2 trường demo (a, b) | dữ liệu seed | 20 SV hoạt động/tenant: lưu nháp mỗi 5 s, tải lại bài 15 s/lần, 60 s |
| B | a, b + 10 tenant nhỏ `cost01..cost10` | thêm 200 SV + 200 tài khoản/tenant | cùng mức tải nền cho **mỗi** tenant (12 × 20 SV), 60 s |

Mười tenant mới được provision bằng đúng đường onboarding thật (`scripts/provision-tenant.ps1`) vào chung schema, sau đó
script xoá sạch dữ liệu và registry của chúng. Mỗi pha lấy khoảng 33 mẫu `docker stats` và một ảnh chụp `pg_stat_activity`
và `pg_database_size`. Hai phép đo phụ phục vụ so sánh với database-per-tenant: (1) mở 50 kết nối PostgreSQL rảnh và đo
RAM tăng thêm của container DB; (2) tạo một database mới, chạy đủ 14 migration, rồi đo kích thước và thời gian.

## 2. Kết quả đo

| Chỉ số | Pha A (2 tenant) | Pha B (12 tenant) | Chênh lệch |
|---|---|---|---|
| Request nền | 639 (9,8 req/s), 0 lỗi | 3.831 (58,9 req/s), 0 lỗi | ×6 |
| Độ trễ p50 / p95 | 3,9 / 10,6 ms | 3,9 / 10,6 ms | không đổi |
| Kết nối PostgreSQL của app (`educore_app`) | 10 | 17 | +7 |
| Kích thước database | 30,91 MiB | 31,38 MiB | +0,47 MiB |
| Số database / schema ứng dụng | 1 / 1 | 1 / 1 | 0 |
| RAM net-db khi có tải | 124,2 MiB | 137,3 MiB | +13,1 MiB |
| RAM net-api khi có tải | 147,5 MiB | 139,5 MiB | nhiễu (−8 MiB) |
| CPU trung bình net-db | 4,2 % | 15,85 % | +11,7 điểm |
| CPU trung bình net-api | 8,3 % | 19,97 % | +11,7 điểm |
| Tổng RAM mọi container (tải / rảnh) | 787,2 / 750,4 MiB | 811,3 / 795,3 MiB | +24,1 / +44,9 MiB |

CPU của RabbitMQ dao động mạnh ở cả hai pha (đỉnh 345–374 %, trung bình 47–48 %) và không phụ thuộc số tenant, nên không
được dùng để tính chi phí biên.

**Chi phí biên mỗi tenant nhỏ (200 SV, 20 SV hoạt động)** = (B − A) / 10:

| Tài nguyên | Mỗi tenant thêm |
|---|---|
| RAM toàn stack khi có tải | ≈ 2,4 MiB (khi rảnh ≈ 4,5 MiB; sai số lấy mẫu cùng bậc độ lớn) |
| Dung lượng database | ≈ 0,05 MiB (200 SV + 200 tài khoản) |
| CPU | ≈ 3,9 điểm % tổng, tức khoảng 0,8 điểm % cho mỗi req/s tải nền. CPU tỷ lệ với **lượng request**, không với số tenant. |
| Kết nối PostgreSQL | 0 cố định cho mỗi tenant. +7 kết nối trong pha B là do đồng thời ×6, pool dùng chung. |
| Migration | 0: thêm tenant không thêm migration, một lần migrate áp dụng cho mọi tenant |
| Thời gian onboarding | 84,3 s cho 10 tenant gồm cả seed 200 SV (≈ 8,4 s/tenant, phần lớn là `dotnet run` của CLI provisioning) |

Như vậy, với shared schema một tenant nhỏ gần như không có chi phí cố định. Chi phí đến từ tải mà tenant đó tạo ra.

## 3. So sánh với database-per-tenant

Đo trực tiếp trên cùng PostgreSQL:

| Chỉ số | Giá trị đo |
|---|---|
| RAM PostgreSQL cho mỗi kết nối rảnh | **1,69 MiB** (50 kết nối, +84,5 MiB) |
| Database rỗng có đủ schema EduCore | **8,58 MiB** |
| Thời gian chạy đủ 14 migration cho một database | **3,37 s** |

Ước tính cho N tenant. Giả định giữ cấu hình pool hiện tại: API `Minimum Pool Size=20`, `Maximum Pool Size=60`; worker và
publisher mỗi tiến trình `Maximum Pool Size=20`; `max_connections=300`. Với database-per-tenant, mỗi tenant cần một pool
riêng vì connection string khác database.

| N tenant | Shared schema (đo/ước tính) | Database-per-tenant (ước tính từ số đo) |
|---|---|---|
| Kết nối tối thiểu (1 API) | 10–17 (đo, không phụ thuộc N) | 20 × N: 12 tenant → 240; 15 tenant → 300 = `max_connections` |
| RAM PostgreSQL cho kết nối rảnh | ≈ 17 × 1,69 ≈ 29 MiB | 240 × 1,69 ≈ 406 MiB ở N = 12; mỗi instance API thêm nhân lần nữa |
| Kết nối tối đa (API + worker + publisher) | 60 + 20 + 20 = 100 | (60 + 20 + 20) × N = 1.200 ở N = 12, vượt `max_connections` ⇒ bắt buộc PgBouncer hoặc giảm pool |
| Dung lượng cố định | 0 | 8,58 MiB × N (≈ 103 MiB ở N = 12, 429 MiB ở N = 50) trước khi có dữ liệu |
| Migration mỗi lần phát hành | 1 lần (14 file ≈ 3,4 s) | N lần: 12 × 3,37 s ≈ 40 s; 50 tenant ≈ 2,8 phút chạy tuần tự, kèm trạng thái "một nửa tenant đã migrate" phải xử lý |
| Sao lưu / khôi phục 1 tenant | phải lọc theo `tenant_id` (chưa có bài thử restore chọn lọc) | `pg_dump` / restore theo database, đơn giản hơn |
| Cách ly khi lỗi truy vấn | dựa vào FORCE RLS + test (44 assertion trên 27 bảng) | cách ly vật lý theo database |

Kết luận cho quy mô hiện tại (nhiều trường nhỏ): shared schema rẻ hơn rõ rệt về kết nối, RAM và vận hành migration.
Database-per-tenant thắng về khôi phục theo tenant và cách ly vật lý. Đó là lý do nó phù hợp làm **lối thoát cho tenant
lớn**, không phải mặc định.

## 4. Ngưỡng tách một tenant lớn ra database riêng

Đề xuất dựa trên số đo của dự án. Nhóm cần phê duyệt trước khi dùng làm chính sách.

Tách tenant ra database (hoặc cụm) riêng khi **một** điều kiện sau đúng trong 2 kỳ thi liên tiếp:

1. **Tải đỉnh.** Tốc độ nộp bài đỉnh dự kiến của tenant vượt khoảng 50 % năng lực nộp bài đã đo của cụm dùng chung. Lần
   burst tốt nhất trên máy này đạt 7.410 ACK/5 s (≈ 1.480 ACK/s, `docs/perf-log.md`) và nút thắt là CPU PostgreSQL. Ngưỡng
   tương ứng ≈ 740 bài nộp/giây, tức khoảng 3.700 SV nộp trong cùng 5 giây. Trên mức đó, quota theo tenant (QA-03 noisy
   neighbour) phải cắt chính tenant này hoặc làm chậm tenant khác.
2. **Chiếm tài nguyên.** Tenant chiếm hơn 30 % CPU PostgreSQL trung bình trong giờ thi, hoặc hơn 30 % dung lượng database.
   Tenant nhỏ trong bài đo chỉ ≈ 0,05 MiB, nên mức này chỉ đạt với trường hàng chục nghìn SV có nhiều năm dữ liệu.
3. **Yêu cầu hợp đồng / pháp lý.** Có cam kết lưu trữ riêng, khoá mã hoá riêng, RPO/RTO riêng hoặc khôi phục theo tenant
   trong thời hạn mà restore lọc theo `tenant_id` chưa chứng minh được.

Cách tách giữ nguyên mô hình code: tenant lớn chạy cùng schema và cùng RLS trên database riêng. `TenantCatalog` trỏ
connection string theo tenant. Tenant nhỏ vẫn ở cụm chung. Phương án này chưa được hiện thực; hiện mọi tenant dùng một
connection string.

## 5. Giới hạn của phép đo

- Một máy, Docker Desktop, mỗi pha 60 s, khoảng 33 mẫu `docker stats`. Sai số RAM vài MiB, cùng bậc với chi phí biên RAM.
- Tải nền nhẹ (≈ 4,9 req/s/tenant), không phải burst kỳ thi. Burst được đo riêng ở QA-01.
- Ước tính database-per-tenant dùng pool hiện tại. Nếu dùng PgBouncer với pool nhỏ hơn thì số kết nối giảm, nhưng dung
  lượng cố định và N lần migration vẫn giữ nguyên.
- Chưa quy đổi ra tiền cloud.
