# Commonality và variability giữa hai tenant

**Dữ liệu mô phỏng – cần xác nhận bằng phỏng vấn thực tế.** A/B là mã tenant mẫu của prototype, không đại diện trường có thật. Cột “hiện thực” chỉ nói về code đang chạy; “đề xuất” chưa có nghĩa đã triển khai.

**Cập nhật 02/12/2026:** Cột “hiện thực” trong bảng dưới đây phản ánh baseline Python tại thời điểm lập bảng. Nhánh .NET mới đã có JWT và CRUD sinh viên, giảng viên, học phần, học kỳ riêng cho A/B; xem [báo cáo Phase 2](../phase2-implementation-report.md). Khác biệt về lịch học, quy chế và plugin vẫn chỉ là giả định, chưa được trường xác nhận.

| Tiêu chí | Tenant A mô phỏng | Tenant B mô phỏng | Phân loại | Variation point / cơ chế | Hiện thực |
|---|---|---|---|---|---|
| Tài khoản | Local demo key | Local demo key khác | Common + variability | SSO provider và membership: cấu hình | Demo key |
| Sinh viên | Danh sách riêng | Danh sách riêng | Common | CRUD trong tenant context | Chưa có |
| Giảng viên | Danh sách riêng | Danh sách riêng | Common | RBAC và phân công môn | Chưa có |
| Môn học | Mã riêng | Mã riêng | Common | CRUD và enrollment | Chưa có |
| Học kỳ | 2 kỳ/năm giả định | 3 kỳ/năm giả định | Variability | Cấu hình lịch học | Chưa có |
| Công thức điểm | 10/30/60 | 20/20/60 | Variability | JSON versioned/rule engine giới hạn | Có bản đọc/tính, chưa có admin version/rollback |
| Thang điểm | 100 giả định | 100 giả định | Common giả định | Cấu hình thang/rounding | Hàm grade 0–100 |
| Quy chế thi | Nộp khi hết giờ giả định | Cho nộp sớm giả định | Variability | Rule cấu hình, kiểm server | Chưa có |
| Điểm danh | QR | Thủ công giả định | Variability | Plugin attendance | A/B có thể bật QR |
| Thời gian làm bài | 60 phút giả định | 90 phút giả định | Variability | Cấu hình exam | Chưa có |
| Nộp muộn | Không cho giả định | Gia hạn theo quyền giả định | Variability | Rule và audit | Chưa có |
| Dashboard | Thống kê chung | Widget riêng giả định | Variability | Dashboard widget plugin | Chưa có |
| Thông báo | Email giả định | In-app giả định | Variability | Post-submission action plugin | Chưa có |

**Nguyên tắc chọn cơ chế:** số liệu/thời lượng/trọng số đổi bằng cấu hình đã kiểm tra tính hợp lệ; quy tắc phức tạp nhưng vẫn biểu diễn an toàn thì dùng rule engine giới hạn, versioned; tích hợp bên ngoài hoặc UI mở rộng dùng plugin ngoài tiến trình có manifest, quyền, timeout. Không cho plugin chạy SQL trực tiếp. Các giả định trên cần được xác nhận theo [phiếu phỏng vấn](../interviews/interview-template.md) trước khi đóng yêu cầu.
