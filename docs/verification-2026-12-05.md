# Slide audit and local verification — 05/12/2026

Source reviewed: `C:/Users/Admin/Downloads/EduCore_Slide.pptx` (18 slides). The earlier screenshot of slide 17 contains a different four-item list than this source file. The original was not modified. Corrected copies are in `deliverables/EduCore_Slide_corrected.pptx` and `.pdf`; `scripts/revise-slide.ps1` reproduces the text corrections. PowerPoint opened the corrected deck and rendered all 18 slides to PDF. Slides 7–9, 11–13, 15–17 were visually inspected; slide 16 initially overflowed and was shortened before the final export.

## Corrections to the slides

- Slides 7–9, 11 and 15 incorrectly presented database-per-tenant as the implemented or chosen .NET architecture. The local .NET stack uses a shared PostgreSQL schema with tenant ID and FORCE RLS. ADR-008 remains Proposed; database-per-tenant is an alternative needing restore and fairness evidence.
- Slides 8 and 15 described IndexedDB as implemented. The actual exam draft uses `localStorage`. The corrected deck names it and reports the new quota test.
- Slides 7, 11–13 implied the worker already grades submissions and that all CRC/plugin extension points are implemented. The worker processes receipt status asynchronously; notification is the tested plugin. The corrected deck marks other extensions and class/enrollment work as design or pending.
- Slide 16 had empty result cells. The corrected deck uses measured local results and keeps each scenario at Fail or Partial. Slide 17 lists remaining work using the current evidence.
- Slide 5 preserves the original S1 target of p95 <1s while noting the newer .NET QA document uses <2s. These thresholds need one approved definition before claiming acceptance. The 8K/5s burst fails either threshold.

## Dashboard delivered and checked

`GET /api/admin/dashboard` requires TenantAdmin and uses `TenantDbSession` so PostgreSQL FORCE RLS and the EF tenant filters apply. It returns tenant-scoped counts for students, courses, exams, active exams, open attempts, submissions today (UTC), receipt states and the 10 most recent receipt IDs/statuses, with `Cache-Control: no-store`. The React admin dashboard polls every 5 seconds while visible, shows its sample time and an error if refresh fails, and does not display stale data as current.

Local API test: Tenant A student count changed 16,049 → 16,050 after creating one test row, while Tenant B stayed 16; Student access and A-token/B-header access both returned HTTP 403. The test row was deleted. Repeatable `tests/integration-dashboard-dotnet.ps1`: A count 16,054 → 16,055, B stayed 17, cross-tenant 403 and anonymous 401; cleanup succeeded. Isolated headless Edge `tests/run-admin-dashboard-browser.ps1`: count automatically updated 16,055 → 16,056 within 12 seconds, without a manual refresh; cleanup succeeded. The running page at `http://127.0.0.1:5174/` was also opened with a TenantAdmin login and showed real database values and recent receipts.

## Rechecked scenarios

| Item | Command / evidence | Result | Full scenario status |
|---|---|---|---|
| QA-01 / S1 load | Previous [8K/55s](../results/qa01-dotnet-8000-55-4e408352d5eb.json) and [8K/5s](../results/qa01-dotnet-8000-5-f67200b635b3.json) raw results | 8K/55s: 8,000 ACK before 60s, p95 503ms, 0 missing acknowledged receipts. 8K/5s: 4,435 ACK, 3,565 client errors, 4 commits without client ACK. No new burst run after a performance change; scheduled pre-scaling is not implemented. | **Fail** |
| A/B grading and RLS | `tests/integration-grading-dotnet.ps1`; `tests/run-rls-dotnet.ps1` | A=8.2, B=8.3; invalid weights rejected; publish/rollback and historical snapshot passed. 23 RLS assertions passed and physical backend connection was reused. | Partial; membership revocation and backup/queue paths remain |
| Notification plugin | `tests/integration-plugin-dotnet.ps1`; [raw](../results/qa04-plugin-20261205-074958.json) | Install, enable, deliver, disable and uninstall passed; Tenant B did not receive A's event; 0 duplicate deliveries; core container unchanged. First sandboxed run could not access Docker and was not counted; unrestricted retry passed. | Partial; grading/dashboard extensions and invalid manifest tests remain |
| Offline 60s and browser quota / R4 | `tests/run-browser-offline-quota.ps1`; [raw](../results/qa02-offline-quota-20261205-075354.json) | Edge Service Worker controlled the page; offline for 60s; reload restored the draft. Browser `localStorage` quota was reached and a simulated `QuotaExceededError` on exam-key writes confirmed the UI shows an error and does not claim an unsaved change was saved. After reconnection, PostgreSQL showed 1 submission and 1 receipt. | Partial; IndexedDB is not implemented, authenticated exam UI still needs online re-login after full process reopen; peer review is external |
| Full browser close/reopen regression | `tests/run-browser-close-reopen.ps1`; [raw](../results/qa02-browser-close-reopen-20261205-080539.json) | Offline shell and local draft survived; authenticated exam UI was not visible until online re-login. After login, the exact answer returned and PostgreSQL had 1 submission/1 receipt. | **In Progress** for offline authenticated reopening |
| QA-05 / S5 tenant onboarding | `tests/integration-provisioning-dotnet.ps1` | Tenant C login, default 8.2 formula, A/C isolation and idempotent provisioning retry passed. Prior technical provisioning time: 18.68s. | Partial; DNS, plugin defaults, failure injection, 50-tenant migration and business-time evidence remain |
| Dashboard and exam regression | `dotnet build EduCore.slnx --no-restore`; `dotnet test EduCore.slnx --no-restore`; `npm.cmd run build`; `tests/integration-exam-dotnet.ps1` | Backend and frontend builds passed; xUnit 6/6; ordinary exam/idempotency/receipt integration passed. | Dashboard delivered; whole-project Definition of Done remains open |

The browser quota check uses actual browser storage exhaustion plus a deterministic write-failure injection for the exam key. It does not prove IndexedDB quota behavior. The test leaves the original user PPTX unchanged and does not claim AWS deployment or production SLA. No peer review by an independent group was performed in this session.

Final `docker compose ps` check: local .NET API, web, worker, publisher, PostgreSQL, RabbitMQ, Redis and notification plugin were Up; PostgreSQL, RabbitMQ, Redis and the plugin reported healthy. The original Python prototype containers also remained Up. Git changes were left uncommitted.

## Bổ sung chiều 05/12/2026 — web admin, audit, burst, noisy neighbor

Branch `feat/admin-audit-and-burst`; stack local dựng mới trên máy Windows 12 luồng (database mới, khác máy của các run cũ). Chi tiết và file thô: [perf-log](perf-log.md).

- `/api/me` và `/api/admin/audit`: 21 assertion integration PASS; RLS mở rộng lên 18 bảng, 28 assertion PASS (`admin_audit_log` không đọc chéo được, chặn DELETE/UPDATE và INSERT chéo tenant).
- Key Redis autosave mới `tenant:{tenantId}:student:{studentId}:attempt:{attemptId}`: tenant A không đọc/ghi được key của B qua API (403/404), không có key nào của A dưới prefix B.
- QA-01 8.000/5s: **vẫn FAIL**. Lần tốt nhất 7.410/8.000 ACK trong 5s, p95 470 ms; lượt lặp lại 6.582 và p95 1.012 ms; 0 mất/trùng/không ACK. Panel admin giữ nguyên logic nhãn ("Đạt mục tiêu" chỉ khi đủ 8.000 ACK trong 5s, p95 < 1s và đối chiếu DB sạch).
- QA-01 8.000/55s: PASS, p95 12,4 ms.
- Noisy neighbor: A p95 khi có B gấp 2,4 lần rồi 0,7 lần baseline ở hai lượt sau thay đổi; chưa ổn định.


## Bổ sung 06/12/2026 — P0–P5 (branch `feat/admin-audit-and-burst`)

Stack local, Windows 12 luồng logic, Docker Desktop. Commit: P0 `542dde4`, P1 `10f145f`, P2 `0ac4b7b`, P3 `438155d`,
P4 `9e4fc52`, P5 `2fa136b`. Mọi số dưới đây lấy từ file trong `results/`.

| Hạng mục | Lệnh | Kết quả | Trạng thái |
|---|---|---|---|
| Dữ liệu demo | `scripts/reset-demo-data.ps1` | Mỗi trường 30 SV, 3 GV, 3 học phần, 2 lớp, bài thi mở 10 câu, bài thi đóng 18 bài có điểm; công thức v1 A `0.2*CC + 0.3*GK + 0.5*CK`, B `CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK` | Đạt |
| P1 nghiệp vụ học tập | `tests/integration-learning-dotnet.ps1`; `tests/run-learning-browser.ps1` | 73 assertion PASS; browser: chấm tự động 1/1, ô bảng điểm 10 | Đạt |
| P2 công thức biểu thức / plugin QR / SSO | `tests/integration-p2-dotnet.ps1`; `tests/run-learning-browser.ps1 -Flow p2-flow` | 53 assertion PASS; plugin treo: mở phiên 504 sau 3.028 ms, nộp bài 202 sau 133 ms; IdP-A vào B 401; browser SSO → QR → SV điểm danh → 1/30 | Đạt |
| P3 autosave client | `tests/run-browser-autosave-lag.ps1` | 30 câu/30 s, 0 lần thiếu bản lưu cục bộ, độ trễ server tối đa 4 s | Đạt |
| P3 restart | `tests/reliability-restart.ps1` | 200 SV × 1 câu/s; restart API/worker/Redis; 0 autosave đã ACK bị mất; tối đa 14,02 s chỉ nằm trên thiết bị; 200/200 biên nhận, 0 mất/trùng; API phục hồi 4,65 s | Đạt |
| QA-02 đóng/mở trình duyệt | `tests/run-browser-close-reopen.ps1` | Shell và bản nháp offline còn; sau đăng nhập lại tự mở lượt thi, khôi phục đáp án; 1 submission/1 receipt | Đạt cho luồng có đăng nhập lại online |
| P4 chi phí | `tests/cost-per-tenant.ps1` | Biên/tenant nhỏ: RAM ≈ 2,4 MiB, DB ≈ 0,05 MiB, 0 kết nối cố định, 0 migration; p95 10,6 ms ở cả 2 và 12 tenant. Database-per-tenant: 1,69 MiB/kết nối, 8,58 MiB/DB, 3,37 s migrate/DB. Xem `docs/cost-model.md` | Đạt (đo local) |
| P5 QA-01 8.000/5s × 3 | `tests/p5-repeat.ps1`, `tests/run-load-dotnet.ps1` | Generator 4 CPU: trung vị 1.983 ACK ≤ 5 s; 8 CPU: 2.944; không giới hạn: 7.494 (6.779–7.957), p95 164–865 ms; 0/9 lượt đạt; 0 mất/trùng | **Chưa đạt** |
| P5 noisy neighbour × 3 | `tests/p5-repeat.ps1 -SkipBurst` | Tỷ lệ p95 A có B / A riêng: trung vị 2,03× (1,06–3,24×); B 2.000/2.000; 0 mất/trùng | **Một phần** |

Lỗi tìm thấy và đã sửa trong đợt này:

- Autosave client: interval đồng bộ bị tạo lại sau mỗi câu trả lời, nên SV trả lời nhanh hơn 5 s/câu không được đồng bộ.
- Tenant catalog refresh lỗi khi `Minimum Pool Size` của API > 5. Tenant mới provision sau khi API khởi động không được
  nhận, và lần chạy reliability đầu thất bại vì lỗi này. File kết quả của lần chạy đó được giữ với tên
  `invalid-run-stale-tenant-catalog-*.json`.
- Sau P1, trang SV không tự mở lại lượt thi đang làm và không liệt kê bài thi ngoài lớp có lượt thi trực tiếp (QA-02).
- Bộ test tích hợp: test provisioning giả định tenant C có sẵn; test P2 phụ thuộc thứ tự với test grading; suite gọi
  worker-fault thiếu tham số `-Stage`. Cả ba đã sửa.

Giới hạn còn lại: QA-01 burst 8.000/5s chưa đạt ở bất kỳ lượt nào; generator chạy chung máy với stack. Noisy neighbour
chưa ổn định dưới 2×. Chưa có restore theo tenant. Ngưỡng tách tenant lớn trong `docs/cost-model.md` mới là đề xuất.

## Bổ sung 06/12/2026 tối — ADR-009 burst

| Hạng mục | Lệnh | Kết quả | Trạng thái |
|---|---|---|---|
| Tính lại lượt cũ theo ADR-009 | `tests/recompute-burst-criteria.ps1` | Trước: 1 đạt / 28 chưa đạt; toàn bộ sau đợt: 12 / 47; tiêu chí cũ 0 / 59 | Đạt |
| Baseline 2 API + 2 worker (bộ sinh tải mới) | `tests/burst-adr009.ps1 -Label baseline` | 0/3; p95 trung vị 2.085 ms (1.563–2.115); ACK ≤ 5 s 4.794 (4.687–5.685); DB 29,88 CPU-giây | Chưa đạt |
| Tạm dừng giờ cao điểm + gom commit | `tests/burst-adr009.ps1 -Label final -PeakDefer -GroupCommit` | 3/3; p95 trung vị 58 ms (42–105); ACK 8.000 mỗi lượt; ACK ≤ 5 s 7.975 (7.965–7.978); DB 20,13 CPU-giây; 0 mất, 0 trùng | Đạt |
| Xác nhận trên image cuối | như trên, `-Label final-image` | 0/3, host bị ứng dụng khác chiếm CPU; file `invalid-host-contention-*` | Không hợp lệ, cần chạy lại |
| RLS | `tests/run-rls-dotnet.ps1` | 44 assertion PASS (2 lần) | Đạt |
| Integration | `tests/run-integration-suite.ps1` | 13/13 PASS (2 lần), group commit bật mặc định | Đạt |
| Reliability-restart | `tests/reliability-restart.ps1` | Lần 1: 198/200 xử lý (race worker/catalog có từ trước) → sửa → lần 2: 200/200, 0 mất, 0 trùng | Đạt sau khi sửa |

## Bổ sung 09/12/2026 — panel QA-01 dùng kho chung

| Hạng mục | Lệnh | Kết quả | Trạng thái |
|---|---|---|---|
| Panel hiện lượt mới nhất khi chạy 2 API | `tests/run-load-demo-panel.ps1` | Lượt `04f29a9516a3`: đúng mã và nhãn "Chưa đạt" sau 117 ms; `apiInstances = 2`; chỉ số phụ 893 khớp | Đạt |
| Nhánh nhãn đạt | `tests/run-load-demo-panel.ps1 -Count 2000 -Seconds 10` | "Đạt (ADR-009) · lượt 2.000/10 s" sau 538 ms; test fail đúng vì chỉ 1 API trả lời | Đạt (hiển thị) |
| Reset demo giữ lượt đo | `scripts/reset-demo-data.ps1` | 3 lượt của tenant a còn nguyên sau reset | Đạt |
| RLS | `tests/run-rls-dotnet.ps1` | 50 assertion PASS (thêm 6 cho `load_test_runs`) | Đạt |
| Browser admin | `tests/run-admin-dashboard-browser.ps1` | PASS: thẻ khớp seed, cross-tenant 403, anonymous 401, 8,2 (v1), audit 5,4 s | Đạt |
| Integration | `tests/run-integration-suite.ps1` | 13/13 PASS (`results/load-demo-store-integration-suite-20261209.log`) | Đạt |
| Xác nhận ADR-009 trên image cuối (chạy lại) | `tests/burst-adr009.ps1 -Label final-image -PeakDefer -GroupCommit` | 3/3; p95 trung vị 96 ms (66–114); ACK 8.000 mỗi lượt; ACK ≤ 5 s 7.923 (7.823–7.947) | Đạt |
| Hẹn giờ bộ sinh tải | `tests/burst-adr009.ps1 -Runs 5 -Label dispatch-precision -PeakDefer -GroupCommit` | 5/5 ĐẠT; started 8.000 mỗi lượt; lag request cuối 0–0,001 ms; p95 trung vị 64 ms (48–256) | Đạt |
