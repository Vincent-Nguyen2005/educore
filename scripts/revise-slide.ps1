param(
    [string]$Source = 'C:\Users\Admin\Downloads\EduCore_Slide.pptx',
    [string]$Destination = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Slide_corrected.pptx')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$folder = Split-Path -Parent $Destination
New-Item -ItemType Directory -Path $folder -Force | Out-Null
Copy-Item -LiteralPath $Source -Destination $Destination -Force

# Each replacement is a complete visible paragraph in the source deck.
$changes = @{
    5 = @(
        @('8.000 lượt/phút ≈ 133 yêu cầu/giây; p95 < 1 s', 'Mục tiêu gốc: 8.000/phút, p95 < 1 s; QA .NET: < 2 s'),
        @('Mất 0 bài đã báo “đã lưu”; khôi phục ≤ 2 phút (đề xuất)', '0 receipt đã ACK bị mất; khôi phục cần đo theo lỗi'),
        @('Fault injection: restart API rồi GET receipt; offline 60 s', 'Restart API/worker; offline và đối chiếu receipt'),
        @('Cài plugin, 0 lần triển khai lại lõi; plugin treo không chặn nộp bài', 'Notification plugin: cài không redeploy core; thử outage'),
        @('Thêm trường mới trong ≤ 1 ngày', 'Mục tiêu thêm trường ≤ 1 ngày; workflow còn thiếu')
    )
    7 = @(
        @('Lỗi dùng chung, plugin riêng từng trường, hàngđợi', 'Stack .NET local: lõi dùng chung, RLS, hàng đợi'),
        @('PostgreSQL', 'PostgreSQL'),
        @('một database mỗi trường', 'shared schema + FORCE RLS'),
        @('3 chấm', '3 xử lý'),
        @('chấm điểm bất đồng bộ', 'xử lý bất đồng bộ'),
        @('SV · GV · Quản trị', 'SV · Quản trị'),
        @('1 Ghi bền + receipt → 2 Phát sự kiện → 3 Worker chấm → 4 Lưu điểm', '1 Commit + receipt → 2 Phát sự kiện → 3 Worker xử lý → 4 Cập nhật trạng thái')
    )
    8 = @(
        @('Mỗi tầng chỉ gọi tầng dưới; plugin chỉ đi qua PluginInterface, không chạm DB', 'Phân lớp thiết kế; .NET local hiện thực một phần'),
        @('Web sinh viên (+IndexedDB) · Web giảng viên · Web quản trị', 'Web sinh viên (localStorage) · Web quản trị'),
        @('PostgreSQL (DB/trường) · Message Queue · Cache · Log/Metrics', 'PostgreSQL (shared schema/RLS) · RabbitMQ · Redis'),
        @('Lỗi và Plugin', 'Lõi và Plugin'),
        @('Điểm danh · Tính điểm', 'Đề xuất: điểm danh, tính điểm')
    )
    9 = @(
        @('Mỗi trường một database: đổi chi phí migration lấy cách ly dữ liệu', 'Đa trường: shared schema + RLS đang chạy; ADR chưa chốt'),
        @('V2 · ĐƯỢC CHỌN', 'PHƯƠNG ÁN ĐỀ XUẤT'),
        @('V1 · ĐÃ THAY', 'LOCAL .NET HIỆN TẠI'),
        @('Đổi từ v1 sang v2 vì ATAM: R2, R3 (tenant context rò, thiếu RLS) làm lộ dữ liệu trường khác. Đánh đổi: thêm migration và connection, cần script tự tạo database để thêm trường trong ≤ 1 ngày.', 'Stack .NET dùng shared schema + FORCE RLS. Database-per-tenant là phương án trong ADR-008, chưa được chốt hoặc triển khai. Cần kiểm chứng restore và noisy neighbor.')
    )
    10 = @(
        @('Plugin chỉ đi qua một interface nên cài thêm không phải triển khai lạilỗi', 'Notification plugin chạy ngoài lõi; các extension khác còn thiếu'),
        @('Plugin điểm danh', 'Điểm danh (đề xuất)'),
        @('Plugin tính điểm', 'Tính điểm (đề xuất)'),
        @('Plugin thông báo', 'Thông báo (đã thử)'),
        @('Giới hạn quyền truy cậplỗi', 'Giới hạn quyền truy cập')
    )
    11 = @(
        @('DB của trường', 'DB shared/RLS'),
        @('SubmissionService', 'Submit API'),
        @('chấm điểm bất đồng bộ', 'xử lý bất đồng bộ'),
        @('xem trạng thái và điểm', 'xem trạng thái biên nhận'),
        @('Critical path kết thúc ở receipt. Chấm bất đồng bộ không chặn nộp bài.', 'Critical path kết thúc ở receipt. Worker xử lý sau, không chặn nộp bài.')
    )
    12 = @(
        @('CRC: sáu lớp của luồng nộp bài, mỗi lớp một trách nhiệm rõ', 'CRC thiết kế: luồng nộp bài và trách nhiệm'),
        @('Tiêu thụ hàng đợi; chấm điểm, lưu kết quả', 'Tiêu thụ hàng đợi; xử lý idempotent'),
        @('Chấm điểmlôzi; gọi plugin tính điểm', 'Tính điểm theo công thức tenant'),
        @('Hấp thụ tải đột biến; phân phối sự kiện', 'Phân phối sự kiện; burst còn Fail')
    )
    14 = @(
        @('R4: trình duyệt cấm hoặc hết quota IndexedDB', 'R4: localStorage bị chặn hoặc hết quota')
    )
    13 = @(
        @('CRC: các lớp đa trường và plugin tách riêng khỏi nghiệp vụ thi', 'CRC thiết kế: một số chức năng vẫn chưa triển khai'),
        @('Tạo, khóa trường; lưu cấu hình tenant', 'Tạo tenant runtime; khóa trường còn thiếu'),
        @('Quản lý khóa học, lớp; ghi danh sinh viên', 'Quản lý học phần; lớp/ghi danh còn thiếu'),
        @('Cài, gỡ, kiểm duyệt plugin; cô lập và timeout', 'Notification plugin: lifecycle, cô lập, timeout'),
        @('Định nghĩa extension point; giới hạn quyền vàolỗi', 'Định nghĩa extension point; giới hạn quyền plugin')
    )
    15 = @(
        @('Mỗi rủi ro được xử lý bằng một thay đổi ở v2 và một cách xác minh', 'Rủi ro: biện pháp local và phần còn phải kiểm chứng'),
        @('v2', 'Local .NET'),
        @('Receipt commit trên DB của trường trước HTTP 202; worker tiêu thụ sau', 'Receipt commit trên DB shared/RLS trước HTTP 202; worker xử lý sau'),
        @('Một database mỗi trường; app role chỉ vào được DB của trường đó; token khớp host', 'Shared schema + FORCE RLS; app role không BYPASSRLS; token khớp tenant'),
        @('Token A gọi object B; kiểm tra quyền và cấu hình connection', 'Token A/B, SQL RLS, pool luân phiên; restore còn thiếu'),
        @('Ghi IndexedDB trước khi báo “đã lưu”; cảnh báo khi lưu lỗi; retry idempotent', 'Dùng localStorage; quota lỗi được báo, không báo lưu thành công'),
        @('Test offline thủ công (chưa thực hiện)', 'Offline 60s + quota localStorage đã thử')
    )
    16 = @(
        @('Năm mục tiêu chất lượng đã có cách đo; kết quả điền sau khi chạy kiểm thử', 'Kết quả kiểm chứng local — 05/12/2026'),
        @('p95 < 1 s ở 8.000 lượt/phút', '8K/phút + burst, p95 < 1s'),
        @('Mất 0 bài đã “đã lưu”', '0 receipt ACK bị mất'),
        @('0 bản ghi trường khác bị truy cập', '0 truy cập chéo tenant'),
        @('0 lần triển khai lại lõi khi cài plugin', 'Plugin không redeploy lõi'),
        @('Thêm trường ≤ 1 ngày', 'Tenant mới ≤ 1 ngày')
    )
    17 = @(
        @('Còn bốn việc chưa kiểm chứng; ưu tiên chạy load test và peer review', 'Bốn nhóm còn thiếu bằng chứng để kết luận đạt'),
        @('Chạy load test burst 8.000 lượt/phút để xác nhận p95 < 1 s (S1)', '8K/55s đạt; burst 8K/5s Fail, cần đo lại sau tối ưu'),
        @('Trình bày v2 cho một nhóm khác và ghi biên bản peer review thật', 'Peer review v2 cần biên bản thật; ADR-008 còn Proposed'),
        @('Thực hiện thủ công test offline 60 s và quota IndexedDB (R4)', 'Offline 60s + quota localStorage đạt; reopen còn hạn chế'),
        @('Tự động hóa tạo database và migration để thêm trường trong ≤ 1 ngày (S5)', 'Tenant C 18,68s; DNS, fault injection, 50 tenant còn thiếu')
    )
}

$zip = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Update)
$changed = @()
try {
    foreach ($number in ($changes.Keys | Sort-Object)) {
        $path = "ppt/slides/slide$number.xml"
        $entry = $zip.GetEntry($path)
        if ($null -eq $entry) { throw "Missing $path" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $document = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        $ns = [Xml.XmlNamespaceManager]::new($document.NameTable)
        $ns.AddNamespace('a', 'http://schemas.openxmlformats.org/drawingml/2006/main')
        $paragraphs = $document.SelectNodes('//a:p', $ns)
        $pairs = $changes[$number]
        if ($pairs.Count -eq 2 -and $pairs[0] -is [string]) { $pairs = ,$pairs }
        foreach ($pair in $pairs) {
            $found = $false
            foreach ($paragraph in $paragraphs) {
                $nodes = $paragraph.SelectNodes('.//a:t', $ns)
                $text = ($nodes | ForEach-Object { $_.InnerText }) -join ''
                if ($text -ceq $pair[0]) {
                    $nodes[0].InnerText = $pair[1]
                    for ($i = 1; $i -lt $nodes.Count; $i++) { $nodes[$i].InnerText = '' }
                    $found = $true
                    $changed += "slide $number : $($pair[0])"
                    break
                }
            }
            if (-not $found) { throw "Text not found in slide $number : $($pair[0])" }
        }
        if ($number -eq 16) {
            $values = @('55s: 503ms; 5s: Fail', 'Chưa đạt', '60s/quota đạt; reopen thiếu', 'Một phần', 'RLS 23/23; revocation thiếu', 'Một phần', 'Notification đạt; khác thiếu', 'Một phần', 'C: 18,68s; workflow thiếu', 'Một phần')
            $index = 0
            foreach ($paragraph in $paragraphs) {
                $nodes = $paragraph.SelectNodes('.//a:t', $ns)
                if ((($nodes | ForEach-Object { $_.InnerText }) -join '') -eq '[__]') {
                    if ($index -ge $values.Count) { throw 'Too many placeholders in slide 16' }
                    $nodes[0].InnerText = $values[$index++]
                }
            }
            if ($index -ne $values.Count) { throw "Expected 10 placeholders, found $index" }
        }
        $entry.Delete()
        $newEntry = $zip.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
        $stream = $newEntry.Open()
        try { $document.Save($stream) } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }
Write-Output "Saved $Destination with $($changed.Count) corrected paragraphs."
