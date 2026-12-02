# EduCore — SE 403, đề tài 4

> **Cập nhật 02/12/2026:** Workspace hiện có nhánh triển khai ASP.NET Core 10 + React/TypeScript song song với prototype Python. Xem mục "Chạy hệ thống .NET đang triển khai" ở cuối file. Các mô tả baseline bên dưới phản ánh trạng thái trước Phase 2 và chưa phải phạm vi hoàn thành của hệ thống mới.

> **Rà soát theo prompt mở rộng 28/11/2026:** repository hiện là prototype Python/Flask với database riêng cho mỗi tenant. Các yêu cầu ASP.NET Core/React, JWT/RBAC, PostgreSQL RLS, RabbitMQ/Redis và quản lý học vụ chưa được triển khai. Xem [kế hoạch](PROJECT_PLAN.md), [công việc](TASKS.md), [ma trận truy vết](docs/requirements/traceability-matrix.md), [mẫu phỏng vấn](docs/interviews/interview-template.md), [bảng biến thiên tenant](docs/requirements/tenant-variability.md), [5 quality scenarios](docs/architecture/quality-attribute-scenarios.md) và [threat model](docs/security/threat-model.md). Không dùng demo key như xác thực production.

LMS SaaS đa trường, tổ chức theo **giai đoạn 0–5** của [hướng dẫn môn](CMUSE%20403%20%E2%80%93%20H%C6%B0%E1%BB%9Bng%20d%E1%BA%ABn%20th%E1%BB%B1c%20hi%E1%BB%87n%20Group%20Project.pdf). Repo có SAD, ADR, view, ATAM và prototype hai tenant. Kết quả đo chưa được tuyên bố khi chưa chạy test.

## Lộ trình và sản phẩm

| Giai đoạn | Tuần / mốc | Bước | Sản phẩm |
|---|---|---|---|
| 0 Khởi động | 1–2 | 1–2 | Phân vai, repo, [assumptions](docs/07-assumptions.md) |
| 1 Drivers | 4 / M1 | 3–6 | [Goals](docs/01-business-goals.md), [stakeholders](docs/02-stakeholders.md), [use cases](docs/03-use-cases.md), [constraints](docs/04-constraints.md), [scenarios](docs/05-qa-scenarios.md), [utility tree](docs/06-utility-tree.md) |
| 2 Thiết kế | 8 / M2 | 7–10 | [Tactics/style](docs/08-tactics-and-style.md), [views](diagrams/README.md), [ADR](adr/README.md) |
| 3 Đánh giá | 11 / M3 | 11–12 | [ATAM và Architecture v2](docs/09-atam.md) |
| 4 Prototype | 14 / M4 | 13–14 | [Code](src/core/app.py), [test](tests/integration.py), [load test](src/loadtest/load.py), [verification](docs/11-verification.md) |
| 5 Hoàn thiện | 15 / M5 | 15 | [SAD](docs/10-sad.md), [slides](docs/slides.md), [vấn đáp](docs/12-presentation.md), [AI log](ai-log.md) |

## Chạy prototype

Cần Docker Desktop đang chạy. Tại thư mục gốc:

```sh
docker compose up --build -d
python tests/integration.py
python tests/restart.py
python -m pip install -r src/loadtest/requirements.txt
python src/loadtest/load.py --users 8000 --seconds 60
```

Demo browser: `http://localhost:8080/static/exam-demo.html`. API key demo là `demo-key-a` và `demo-key-b`; đây chỉ là credential thử nghiệm, không phải SSO production. Lần đầu PostgreSQL init tạo hai DB, hai role độc lập. Sau khi đổi init SQL, cần tạo **volume mới có chủ đích** hoặc migration vì init script chỉ chạy khi DB chưa tồn tại. Không xóa volume nếu còn bài làm cần giữ.

Unit test không cần Docker:

```sh
python -m unittest discover -s tests -v
```

Load script ghi `load-results.json` gồm raw latency, thời điểm bắt đầu và summary. [Kết quả đo thực tế](docs/11-verification.md) có run 8.000/60s hợp lệ với p95 266,65ms trên máy local; không lấy số đo máy cá nhân để khẳng định SLA production. Dockerfile dùng `--trusted-host` cho pip vì môi trường phát triển hiện lỗi CA; production phải cấu hình CA đáng tin cậy và bỏ tùy chọn này.

## Phạm vi và việc cần người thật hoàn tất

- Phỏng vấn ít nhất hai giảng viên/cán bộ đào tạo, điền [bảng khác biệt tenant](docs/07-assumptions.md).
- Nhóm xác nhận phân vai, các ADR, tổ chức peer review và ghi nhận phản hồi thật vào [ATAM](docs/09-atam.md).
- Chạy lại integration/load/restart test trên hạ tầng mục tiêu; mở rộng browser test cho crash/quota, kiểm tra TLS/SSO và autosave nền đồng thời theo [verification](docs/11-verification.md).
- Mỗi thành viên review code AI tạo, điền người review và quyết định giữ/sửa/bỏ trong [AI log](ai-log.md), luyện vấn đáp chéo.

Prototype chỉ bao phủ exam, tenant routing, grading và plugin QR. Course/content, SSO, plagiarism và báo cáo được mô tả ở view và contract nhưng chưa là tính năng chạy được. SLO p95 và 0 mất bài chưa được xác nhận.

## Chạy hệ thống .NET đang triển khai

Yêu cầu .NET SDK 10, Node 24, Docker Desktop. Prototype Python và volume của nó được giữ riêng. Tạo `.env.dotnet` từ `.env.dotnet.example`, điền mật khẩu PostgreSQL, JWT key dài tối thiểu 32 byte và mật khẩu quản trị demo bằng giá trị ngẫu nhiên; file này được gitignore.

```powershell
docker compose --env-file .env.dotnet -f compose.dotnet.yaml up -d net-db
dotnet build EduCore.slnx
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/run-dotnet-local.ps1
```

Ở terminal khác:

```powershell
cd frontend
$env:NODE_OPTIONS='--use-system-ca' # chỉ khi máy dùng CA của hệ thống cho npm registry
npm.cmd ci
npm.cmd run dev
```

Truy cập `http://127.0.0.1:5173`, chọn tenant A hoặc B và đăng nhập bằng email/mật khẩu trong `.env.dotnet`. API local ở `http://127.0.0.1:8082`; OpenAPI ở `/openapi/v1.json`; health ở `/health/live` và `/health/ready`. Vite proxy `/api` sang API local. Chạy `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/start-dotnet-stack.ps1` để publish .NET/React tại máy và đóng gói API/web trong Docker; web ở `http://127.0.0.1:5174` khi build image hoàn tất. Compose dùng Dockerfile local vì container trong môi trường này không tin cậy chuỗi CA của NuGet; Dockerfile nhiều giai đoạn vẫn có cho môi trường có CA phù hợp.

Kiểm thử đã chạy: `dotnet test EduCore.slnx --no-restore`, `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/integration-dotnet.ps1`, `npm.cmd run build` trong `frontend`. SQL `database/migrations/001_dotnet_shared_schema.sql` được áp dụng vào database mới bởi init script khi volume mới được tạo. Vai trò `educore_app` không có BYPASSRLS; test SQL nằm ở `database/tests/rls-dotnet.sql`.

Hiện backend mới hỗ trợ đăng nhập JWT và CRUD sinh viên, học phần, giảng viên, học kỳ theo tenant; frontend dùng API thật. Chưa có lớp/ghi danh, thi cử .NET, refresh token, RabbitMQ, Redis và toàn bộ stack mục tiêu. Chi tiết ở `TASKS.md`.

Báo cáo build, kiểm thử, container, endpoint và các giới hạn: [Phase 2 implementation report](docs/phase2-implementation-report.md).
