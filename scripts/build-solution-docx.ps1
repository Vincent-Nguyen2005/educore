param([string]$Destination = (Join-Path $PSScriptRoot '..\deploy\EduCore_solution_source.docx'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression

function Escape-Xml([string]$Value) { [System.Security.SecurityElement]::Escape($Value) }
$body = [System.Text.StringBuilder]::new()
function Add-Paragraph([string]$Text, [string]$Style = 'Normal') {
    $escaped = Escape-Xml $Text
    [void]$body.Append("<w:p><w:pPr><w:pStyle w:val=`"$Style`"/></w:pPr><w:r><w:t xml:space=`"preserve`">$escaped</w:t></w:r></w:p>")
}
function Add-Heading([string]$Text, [int]$Level = 1) { Add-Paragraph $Text "Heading$Level" }
function Add-Bullet([string]$Text) { Add-Paragraph "•  $Text" 'Bullet' }
function Add-Table([string[]]$Headers, [object[]]$Rows) {
    [void]$body.Append('<w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/><w:tblBorders><w:top w:val="single" w:sz="4" w:color="B9C8C8"/><w:left w:val="single" w:sz="4" w:color="B9C8C8"/><w:bottom w:val="single" w:sz="4" w:color="B9C8C8"/><w:right w:val="single" w:sz="4" w:color="B9C8C8"/><w:insideH w:val="single" w:sz="4" w:color="D9E2E2"/><w:insideV w:val="single" w:sz="4" w:color="D9E2E2"/></w:tblBorders></w:tblPr>')
    for ($r = -1; $r -lt $Rows.Count; $r++) {
        [void]$body.Append('<w:tr>')
        $current = if ($r -eq -1) { $Headers } else { $Rows[$r] }
        foreach ($cell in $current) {
            $escaped = Escape-Xml ([string]$cell)
            $shade = if ($r -eq -1) { '<w:shd w:fill="D9F1EB"/>' } else { '' }
            $weight = if ($r -eq -1) { '<w:rPr><w:b/></w:rPr>' } else { '' }
            [void]$body.Append("<w:tc><w:tcPr>$shade</w:tcPr><w:p><w:r>$weight<w:t xml:space=`"preserve`">$escaped</w:t></w:r></w:p></w:tc>")
        }
        [void]$body.Append('</w:tr>')
    }
    [void]$body.Append('</w:tbl>')
}

Add-Paragraph 'EDUCORE' 'Title'
Add-Paragraph 'CÁCH GIẢI QUYẾT BÀI TOÁN HỌC VỤ ĐA TRƯỜNG' 'Subtitle'
Add-Paragraph 'Tài liệu đối chiếu triển khai local và bằng chứng kiểm thử • 05/12/2026' 'Meta'
Add-Paragraph 'Phạm vi: hệ thống ASP.NET Core 10 + React/TypeScript đang chạy local. Prototype Python là baseline riêng; kiến trúc AWS là đề xuất, chưa được triển khai.'

Add-Heading '1. Bài toán cần giải quyết'
Add-Paragraph 'EduCore phục vụ nhiều trường trên cùng nền tảng học vụ. Sinh viên cần học, làm bài thi, tự lưu nháp và nộp bài an toàn; mỗi trường có dữ liệu, quy chế điểm và plugin riêng. Tải nộp bài tập trung cuối giờ thi có thể lên tới 8.000 lượt/phút và xuất hiện burst rất ngắn. Hệ thống phải bảo vệ dữ liệu giữa các trường, xác nhận bài nộp bền vững, khôi phục khi mất mạng, mở rộng tenant và cung cấp số liệu vận hành cho quản trị viên.'
Add-Paragraph 'Các vai trò được mô tả trong yêu cầu gốc gồm sinh viên, giảng viên, quản trị trường và quản trị hệ thống. Phần triển khai .NET hiện chưa bao phủ toàn bộ 18 yêu cầu chức năng; những chức năng còn thiếu được nêu rõ ở mục 7.'

Add-Heading '2. Mục tiêu, ràng buộc và phạm vi đã triển khai'
Add-Table @('Mục tiêu', 'Cách tiếp cận hiện tại', 'Giới hạn hiện tại') @(
    @('Cách ly tenant', 'JWT/membership, tenant resolution, EF filter và PostgreSQL FORCE RLS.', 'ADR-008 vẫn Proposed; restore chọn lọc theo tenant và revocation còn thiếu.'),
    @('Nộp bài đáng tin cậy', 'Commit submission, receipt và outbox trong transaction trước khi trả HTTP 202; xử lý RabbitMQ bất đồng bộ.', 'Burst 8K/5s chưa đạt; còn 4 commit mà client không thấy ACK.'),
    @('Làm bài khi mất mạng', 'Service Worker cache app shell; bản nháp localStorage theo tenant/student/exam/attempt; đồng bộ theo revision.', 'Mở lại toàn bộ trình duyệt offline chưa hiện UI bài thi nếu cần xác thực lại.'),
    @('Tùy biến trường', 'Công thức điểm theo tenant và version; notification plugin ngoài tiến trình.', 'Các extension grading/dashboard chưa hoàn chỉnh.'),
    @('Quan sát vận hành', 'Dashboard TenantAdmin truy vấn PostgreSQL theo tenant mỗi 5 giây; panel thử tải lấy tiến độ mỗi giây.', 'Đây là polling gần thời gian thực, không phải luồng WebSocket. Bài thử tải khởi chạy từ terminal quản trị.')
)

Add-Heading '3. Kiến trúc giải pháp local'
Add-Paragraph 'React/TypeScript cung cấp đăng nhập, trang học vụ, giao diện làm bài thi và dashboard admin. ASP.NET Core API xác thực JWT, kiểm tra vai trò và membership tenant, áp quy tắc nghiệp vụ rồi truy cập PostgreSQL qua EF Core. Dữ liệu .NET dùng một database/shared schema với tenant_id. Role ứng dụng không có BYPASSRLS; FORCE RLS và tenant context trong transaction chặn truy cập chéo kể cả khi truy vấn SQL thiếu WHERE. RabbitMQ nhận sự kiện outbox, worker cập nhật trạng thái receipt; Redis phục vụ cache theo tenant. Notification plugin chạy tách tiến trình và có vòng đời cài/bật/tắt/gỡ.'
Add-Paragraph 'Một lớp admission giới hạn số submission đồng thời theo tenant. Đây là biện pháp giảm tranh chấp tài nguyên, chưa chứng minh được công bằng tải hoặc mục tiêu burst. Kiến trúc database-per-tenant của prototype Python không phải kiến trúc .NET hiện tại; ADR-008 chưa được phê duyệt cuối cùng.'
Add-Heading '3.1 Luồng xác thực và cô lập dữ liệu' 2
Add-Bullet 'Người dùng chọn mã trường và đăng nhập; API cấp JWT có định danh, role và tenant sau khi xác thực membership.'
Add-Bullet 'Mỗi request đối chiếu tenant trong token với tenant được giải quyết từ request. API TenantAdmin như /api/admin/dashboard từ chối anonymous (401), sai role hoặc sai tenant (403).'
Add-Bullet 'TenantDbSession đặt tenant context trong transaction; EF filter và PostgreSQL FORCE RLS giới hạn SELECT/INSERT/UPDATE/DELETE. Không dùng client-supplied tenant ID như bằng chứng quyền truy cập.'
Add-Heading '3.2 Luồng làm bài và nộp bài' 2
Add-Bullet 'Khi làm bài, frontend ghi bản nháp local vào khóa gắn tenant ID, student ID, exam ID và attempt ID; autosave server theo revision để tránh ghi đè bản mới.'
Add-Bullet 'Khi nộp, API kiểm tra quyền, attempt và deadline phía server; submission, receipt và outbox được commit đồng thời. Chỉ sau commit API mới trả 202 và receipt ID.'
Add-Bullet 'Publisher gửi outbox sang RabbitMQ; worker xử lý idempotent và cập nhật trạng thái. Client có thể tra receipt. Deadline không được kéo dài chỉ vì offline.'
Add-Heading '3.3 Dashboard quản trị gần thời gian thực' 2
Add-Paragraph 'GET /api/admin/dashboard chỉ dành cho TenantAdmin. Endpoint trả thời điểm lấy mẫu, số sinh viên, học phần, bài thi, bài thi đang mở, lượt thi chưa nộp, số bài nộp hôm nay theo UTC, số receipt đang/đã xử lý và 10 receipt gần nhất. API đặt Cache-Control: no-store. React tự gọi lại sau mỗi 5 giây khi tab đang hiển thị, cho phép làm mới thủ công và thông báo nếu số liệu cũ do lỗi mạng. Đây là số liệu thực từ PostgreSQL trong phạm vi tenant, không dùng dữ liệu giả.'
Add-Paragraph 'Panel kiểm chứng tải gọi GET /api/admin/load-demo mỗi giây khi tab đang mở. API chỉ đọc tệp tiến độ thuộc tenant đăng nhập từ volume read-only; anonymous trả 401, token tenant A với header tenant B trả 403. Bài thử phải được operator chạy tại terminal bằng tests/run-load-dotnet.ps1; trang admin chỉ quan sát và trình chiếu, không cấp quyền kích hoạt tải lớn qua web. Panel hiển thị mã lần chạy, thời gian, số request bắt đầu, ACK, lỗi, số bắt đầu/ACK trong đúng cửa sổ 5 giây, p95 và đối chiếu PostgreSQL. Nhãn “đạt” chỉ hiện nếu đủ 8.000 ACK trong 5 giây, p95 dưới ngưỡng gốc 1 giây và không mất/trùng.'

Add-Heading '4. Thiết kế an toàn và khả năng phục hồi'
Add-Bullet 'JWT/RBAC và tenant membership chặn API trái quyền; RLS là lớp phòng vệ cuối đối với lỗi truy vấn thiếu tenant predicate.'
Add-Bullet 'Service Worker chỉ cache HTML/CSS/JS và tài nguyên giao diện cần thiết; không cache API, JWT, dữ liệu đề thi hoặc bài nộp. Bản nháp nằm trong localStorage và được giao diện phân tách theo danh tính/tenant.'
Add-Bullet 'Khi localStorage hết quota hoặc bị chặn, giao diện báo lỗi thay vì tuyên bố đã lưu. Sau reconnect, đồng bộ theo revision và dùng idempotency key để hạn chế ghi trùng.'
Add-Bullet 'Receipt đã ACK tồn tại trong PostgreSQL; outbox, retry/DLQ và worker idempotent hỗ trợ khôi phục sau lỗi process/broker. Các phép đo RPO/RTO tổng thể vẫn cần bổ sung.'
Add-Bullet 'Không đưa mật khẩu/JWT secret vào slide hay tài liệu này; demo credential nằm trong file cấu hình local bị gitignore.'

Add-Heading '5. Bằng chứng kiểm chứng tại local (05/12/2026)'
Add-Table @('Hạng mục', 'Kết quả đo/kiểm tra', 'Đánh giá') @(
    @('Build và unit test', 'dotnet build và dotnet test thành công; xUnit 6/6. npm run build thành công.', 'Đạt cho mã đã kiểm thử'),
    @('Dashboard admin', 'Integration: số sinh viên A tăng 1 khi tạo dữ liệu thử, B không đổi; sai tenant 403, anonymous 401. Browser tự cập nhật trong 12s.', 'Đạt cho dashboard local'),
    @('QA-01 tải thường', '8.000/8.000 ACK trước 60s ở lịch 55s; p95 503ms; 0 receipt đã ACK mất.', 'Đạt nhánh tải thường'),
    @('QA-01 burst mới nhất', 'Run 27b9428742f2: 8.000 tạo, 3.320 bắt đầu/5s, 128 ACK/5s; cuối lượt 4.243 ACK, 3.757 lỗi, p95 25.034,63ms; 4.255 commit, 12 commit không ACK, 0 trùng/mất ACK.', 'Fail; chưa đạt scenario'),
    @('QA-02 offline/quota', 'Offline 60s, reload khôi phục draft; quota error được báo; reconnect tạo 1 submission/1 receipt. Full browser reopen cần online re-login.', 'Một phần'),
    @('QA-03 RLS', '23 assertions trên 17 bảng; 100 request A/B xen kẽ qua pool hai connection; cross-tenant bị chặn.', 'Một phần: revocation/restore còn thiếu'),
    @('QA-04 plugin và điểm', 'Grading A=8,2/B=8,3, version/rollback; notification plugin lifecycle và A/B isolation đạt.', 'Một phần: extension khác còn thiếu'),
    @('QA-05 onboarding', 'Tenant C được tạo trong 18,68s kỹ thuật; login, cách ly và retry idempotent đạt.', 'Một phần: workflow 24h chưa chứng minh'),
    @('Noisy neighbor', 'Khi B nộp 2.000/10s, A p95 khoảng 1,64s so với baseline riêng 55ms.', 'Fail với mục tiêu suy giảm ≤2×')
)
Add-Paragraph 'Lượt thử 8K/5s trước đó trong cùng ngày (0d7a99cdc06b) có 3.304 bắt đầu/5s, 66 ACK/5s, 3.276 ACK cuối lượt và 4.724 lỗi. Lượt mới nhất 27b9428742f2 được chạy bằng runner có tiến độ trực tiếp; các số ở bảng trên là lượt này. Cả hai đều không đạt. Cấu hình token bucket hiện tại chỉ nạp 200 token/giây sau 400 token ban đầu, nên phải thiết kế lại admission, năng lực API/DB và scale có lịch trước khi kỳ vọng 8.000 ACK trong 5 giây. Kết quả local không chứng minh SLA AWS hoặc production.'

Add-Heading '6. Cách chạy và trình diễn'
Add-Paragraph 'Yêu cầu: Docker Desktop, .NET SDK 10, Node/NPM và file .env.dotnet tạo từ .env.dotnet.example với giá trị bí mật riêng. Từ thư mục dự án chạy: powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-dotnet-stack.ps1. Web Docker: http://127.0.0.1:5174; API: http://127.0.0.1:8082; health: /health/live và /health/ready.'
Add-Paragraph 'Kịch bản trình diễn: đăng nhập bằng TenantAdmin local; mở dashboard và quan sát thời điểm cập nhật. Từ terminal dự án chạy powershell -NoProfile -ExecutionPolicy Bypass -File tests/run-load-dotnet.ps1 -Count 8000 -Seconds 5 -Tenant a. Panel tự cập nhật tiến độ mỗi giây và kết quả sau khi worker drain. Bài thử tạo dữ liệu trong tenant A; nếu có commit không ACK, runner giữ các bản ghi thử để điều tra thay vì xóa bằng chứng. Không chạy bài thử trên môi trường production.'
Add-Paragraph 'Kịch bản bổ sung: tạo một sinh viên qua API/giao diện có quyền; số sinh viên tenant A tăng trong khoảng 5–12 giây, tenant B không đổi. Đăng nhập Student để mở attempt, nhập đáp án, thử offline/reload, reconnect và nộp; tra receipt và kiểm tra chỉ có một submission. Không công bố password demo trong tài liệu nộp.'
Add-Paragraph 'Lệnh kiểm tra có thể chạy lại: dotnet build EduCore.slnx --no-restore; dotnet build tests/EduCore.LoadTests/EduCore.LoadTests.csproj --no-restore; dotnet test EduCore.slnx --no-restore; npm.cmd run build (trong frontend); powershell -File tests/integration-dashboard-dotnet.ps1; powershell -File tests/run-admin-dashboard-browser.ps1. Các integration test khác và load test cần Docker stack hoạt động.'

Add-Heading '7. Phần chưa hoàn thành và hướng giải quyết'
Add-Table @('Ưu tiên', 'Khoảng trống', 'Việc cần làm và tiêu chí chấp nhận') @(
    @('P0', 'Burst 8K/5s và ambiguous ACK', 'Đo CPU, DB pool, queue depth; tối ưu/scale có lịch; client tra receipt bằng idempotency key sau timeout; chạy lại 8K/5s và đối chiếu DB.'),
    @('P0', 'Noisy neighbor', 'Cô lập tài nguyên theo tenant hoặc triển khai dedicated placement khi cần; đo lại A/B và so với baseline ≤2× nếu đây là ngưỡng được chấp thuận.'),
    @('P1', 'Offline reopen và IndexedDB', 'Thiết kế xác thực offline an toàn cho thiết bị dùng chung; nếu yêu cầu IndexedDB là bắt buộc thì chuyển lưu nháp và test quota đúng loại storage.'),
    @('P1', 'Tenant security/recovery', 'Kiểm thử membership revocation, cache/queue/backup isolation, restore chọn lọc và RPO/RTO ở nhiều điểm lỗi.'),
    @('P1', 'Module và plugin', 'Hoàn thiện lớp/ghi danh, refresh/logout và các extension grading/dashboard; test tương thích và manifest lỗi.'),
    @('P2', 'Onboarding và quyết định kiến trúc', 'Bổ sung DNS, plugin defaults, failure injection, migration 50 tenant; peer review độc lập; phê duyệt ADR-008 sau so sánh thực nghiệm.')
)

Add-Heading '8. Kết luận'
Add-Paragraph 'EduCore đã có nền tảng .NET/React chạy local, khả năng cách ly tenant bằng RLS, luồng receipt/outbox bền vững, làm bài offline ở phạm vi đã thử, tùy biến điểm, notification plugin và dashboard admin lấy dữ liệu thật. Hệ thống chưa đạt toàn bộ Definition of Done: đặc biệt burst 8K/5s và noisy neighbor chưa đạt; các kịch bản QA-02 đến QA-05 mới có bằng chứng một phần. Cần hoàn tất các mục ưu tiên ở trên trước khi tuyên bố đạt yêu cầu production.'

Add-Heading '9. Tài liệu và mã nguồn đối chiếu'
Add-Paragraph 'Repository: docs/verification-2026-12-05.md; docs/phase4-part2-report.md; docs/architecture/quality-attribute-scenarios.md; adr/008-tenancy-decision-matrix.md; TASKS.md. Mã nguồn: src/EduCore.Api/AdminDashboardEndpoints.cs; frontend/src/LiveDashboard.tsx; tests/EduCore.LoadTests/Program.cs; frontend/src/StudentExam.tsx; frontend/public/sw.js. Bằng chứng thô: results/qa01-dotnet-8000-55-4e408352d5eb.json; results/qa01-dotnet-8000-5-27b9428742f2.json; results/qa01-progress-a.json; results/qa02-offline-quota-20261205-075354.json; results/qa04-plugin-20261205-074958.json.'

$documentXml = @"
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>$($body.ToString())<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134"/></w:sectPr></w:body></w:document>
"@
$stylesXml = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Aptos" w:hAnsi="Aptos" w:eastAsia="Aptos"/><w:sz w:val="21"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="120" w:line="276" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults><w:style w:type="paragraph" w:styleId="Normal"><w:name w:val="Normal"/></w:style><w:style w:type="paragraph" w:styleId="Title"><w:name w:val="Title"/><w:pPr><w:spacing w:after="120"/></w:pPr><w:rPr><w:b/><w:color w:val="119B81"/><w:sz w:val="42"/></w:rPr></w:style><w:style w:type="paragraph" w:styleId="Subtitle"><w:name w:val="Subtitle"/><w:pPr><w:spacing w:after="240"/></w:pPr><w:rPr><w:b/><w:color w:val="163A4D"/><w:sz w:val="28"/></w:rPr></w:style><w:style w:type="paragraph" w:styleId="Meta"><w:name w:val="Meta"/><w:rPr><w:i/><w:color w:val="607985"/><w:sz w:val="19"/></w:rPr></w:style><w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:pPr><w:keepNext/><w:spacing w:before="280" w:after="120"/></w:pPr><w:rPr><w:b/><w:color w:val="087F70"/><w:sz w:val="27"/></w:rPr></w:style><w:style w:type="paragraph" w:styleId="Heading2"><w:name w:val="heading 2"/><w:pPr><w:keepNext/><w:spacing w:before="200" w:after="90"/></w:pPr><w:rPr><w:b/><w:color w:val="163A4D"/><w:sz w:val="23"/></w:rPr></w:style><w:style w:type="paragraph" w:styleId="Bullet"><w:name w:val="Bullet"/><w:pPr><w:ind w:left="340" w:hanging="200"/></w:pPr></w:style></w:styles>
'@
$stage = Join-Path ([IO.Path]::GetTempPath()) ('educore-docx-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $stage '_rels'), (Join-Path $stage 'word/_rels'), (Join-Path $stage 'docProps') -Force | Out-Null
try {
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText((Join-Path $stage '[Content_Types].xml'), '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>', $utf8)
    [IO.File]::WriteAllText((Join-Path $stage '_rels/.rels'), '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>', $utf8)
    [IO.File]::WriteAllText((Join-Path $stage 'word/_rels/document.xml.rels'), '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>', $utf8)
    [IO.File]::WriteAllText((Join-Path $stage 'word/document.xml'), $documentXml, $utf8)
    [IO.File]::WriteAllText((Join-Path $stage 'word/styles.xml'), $stylesXml, $utf8)
    [IO.File]::WriteAllText((Join-Path $stage 'docProps/core.xml'), '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>EduCore - Cach giai quyet bai toan</dc:title><dc:subject>Giai phap kien truc va ket qua kiem chung local</dc:subject></cp:coreProperties>', $utf8)
    $directory = Split-Path -Parent $Destination
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Force }
    $archive = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in [IO.Directory]::GetFiles($stage, '*', [IO.SearchOption]::AllDirectories)) {
            $relative = $file.Substring($stage.Length + 1).Replace('\', '/')
            $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $sourceStream = [IO.File]::OpenRead($file)
            $targetStream = $entry.Open()
            try { $sourceStream.CopyTo($targetStream) } finally { $targetStream.Dispose(); $sourceStream.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { Remove-Item -LiteralPath $stage -Recurse -Force }
Write-Output "Created $Destination"
