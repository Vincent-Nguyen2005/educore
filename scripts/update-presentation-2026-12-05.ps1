param(
    [string]$Source = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Slide_corrected.pptx'),
    [string]$Destination = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Slide_2026-12-05.pptx')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Copy-Item -LiteralPath $Source -Destination $Destination -Force
$replacements = @{
    2 = @(
        @('Slide 17–18', 'Slide 17–19')
    )
    7 = @(
        @('Stack .NET local: lõi dùng chung, RLS, hàng đợi', 'Stack .NET local: RLS, receipt và dashboard 5s'),
        @('SV · Quản trị', 'SV · Admin (5s)'),
        @('API Gateway', 'ASP.NET API')
    )
    8 = @(
        @('Web sinh viên (localStorage) · Web quản trị', 'Web sinh viên (localStorage) · Dashboard admin 5s'),
        @('API Gateway', 'ASP.NET Core API')
    )
    9 = @(
        @('PHƯƠNG ÁN ĐỀ XUẤT', 'PHƯƠNG ÁN CẦN ĐÁNH GIÁ')
    )
    11 = @(
        @('API Gateway', 'ASP.NET API')
    )
    12 = @(
        @('ApiGateway', 'ASP.NET API')
    )
    15 = @(
        @('Shared schema + RLS', 'Python: DB riêng/tenant')
    )
    16 = @(
        @('Kết quả kiểm chứng local — 05/12/2026', 'QA local + dashboard admin — 05/12/2026'),
        @('55s: 503ms; 5s: Fail', '128 ACK/5s; p95 25s')
    )
    17 = @(
        @('8K/55s đạt; burst 8K/5s Fail, cần đo lại sau tối ưu', '8K/55s đạt; 8K/5s: 128 ACK/5s, 3.757 lỗi; Fail'),
        @('Peer review v2 cần biên bản thật; ADR-008 còn Proposed', 'Noisy neighbor ~30×; ADR-008 Proposed; peer review còn thiếu')
    )
}
$zip = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Update)
$count = 0
try {
    foreach ($slide in ($replacements.Keys | Sort-Object)) {
        $path = "ppt/slides/slide$slide.xml"
        $entry = $zip.GetEntry($path)
        if (-not $entry) { throw "Missing $path" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { [xml]$document = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $namespace = [Xml.XmlNamespaceManager]::new($document.NameTable)
        $namespace.AddNamespace('a', 'http://schemas.openxmlformats.org/drawingml/2006/main')
        $paragraphs = $document.SelectNodes('//a:p', $namespace)
        $pairs = $replacements[$slide]
        if ($pairs.Count -eq 2 -and $pairs[0] -is [string]) { $pairs = ,$pairs }
        foreach ($pair in $pairs) {
            $found = $false
            foreach ($paragraph in $paragraphs) {
                $nodes = $paragraph.SelectNodes('.//a:t', $namespace)
                $visible = ($nodes | ForEach-Object { $_.InnerText }) -join ''
                if ($visible -ceq $pair[0]) {
                    $nodes[0].InnerText = $pair[1]
                    for ($i = 1; $i -lt $nodes.Count; $i++) { $nodes[$i].InnerText = '' }
                    $found = $true
                    $count++
                    break
                }
            }
            if (-not $found) { throw "Text not found on slide $slide : $($pair[0])" }
        }
        $entry.Delete()
        $newEntry = $zip.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
        $stream = $newEntry.Open()
        try { $document.Save($stream) } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }
Write-Output "Updated $count paragraphs: $Destination"
