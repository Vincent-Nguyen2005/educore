param(
    [string]$Source = (Join-Path $PSScriptRoot '..\deploy\EduCore_solution_source.docx'),
    [string]$Destination = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Giai_phap_bai_toan_2026-12-05.docx'),
    [string]$Pdf = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Giai_phap_bai_toan_2026-12-05.pdf')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$sourcePath = (Resolve-Path -LiteralPath $Source).Path
$archive = [IO.Compression.ZipFile]::OpenRead($sourcePath)
try {
    $entry = $archive.GetEntry('word/document.xml')
    if (-not $entry) { throw 'Missing word/document.xml' }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { [xml]$document = $reader.ReadToEnd() } finally { $reader.Dispose() }
} finally { $archive.Dispose() }
$ns = [Xml.XmlNamespaceManager]::new($document.NameTable)
$ns.AddNamespace('w', 'http://schemas.openxmlformats.org/wordprocessingml/2006/main')
function Encode-Html([string]$Text) { [System.Net.WebUtility]::HtmlEncode($Text) }
function Node-Text($Node) { (($Node.SelectNodes('.//w:t', $ns) | ForEach-Object { $_.InnerText }) -join '') }
$html = [Text.StringBuilder]::new()
[void]$html.Append('<!doctype html><html><head><meta charset="utf-8"><style>@page{size:A4;margin:20mm}body{font-family:Aptos,Arial,sans-serif;font-size:10.5pt;color:#17232f;line-height:1.35}h1{color:#087f70;font-size:16pt;margin-top:18pt}h2{color:#163a4d;font-size:13pt;margin-top:12pt}.title{color:#119b81;font-size:24pt;font-weight:bold;margin-bottom:2pt}.subtitle{color:#163a4d;font-size:16pt;font-weight:bold}.meta{color:#607985;font-size:9.5pt;font-style:italic}p{margin:0 0 7pt}.bullet{margin-left:16pt}table{border-collapse:collapse;width:100%;margin:7pt 0 11pt}th,td{border:1px solid #bacaca;padding:5pt;vertical-align:top;font-size:9pt}th{background:#d9f1eb}tr{page-break-inside:avoid}</style></head><body>')
foreach ($node in $document.SelectSingleNode('//w:body', $ns).ChildNodes) {
    if ($node.LocalName -eq 'p') {
        $value = Encode-Html (Node-Text $node)
        $styleNode = $node.SelectSingleNode('./w:pPr/w:pStyle', $ns)
        $style = if ($styleNode) { $styleNode.GetAttribute('val', 'http://schemas.openxmlformats.org/wordprocessingml/2006/main') } else { 'Normal' }
        switch ($style) {
            'Title' { [void]$html.Append("<p class='title'>$value</p>") }
            'Subtitle' { [void]$html.Append("<p class='subtitle'>$value</p>") }
            'Meta' { [void]$html.Append("<p class='meta'>$value</p>") }
            'Heading1' { [void]$html.Append("<h1>$value</h1>") }
            'Heading2' { [void]$html.Append("<h2>$value</h2>") }
            'Bullet' { [void]$html.Append("<p class='bullet'>$value</p>") }
            default { [void]$html.Append("<p>$value</p>") }
        }
    }
    elseif ($node.LocalName -eq 'tbl') {
        [void]$html.Append('<table>')
        $index = 0
        foreach ($row in $node.SelectNodes('./w:tr', $ns)) {
            [void]$html.Append('<tr>')
            foreach ($cell in $row.SelectNodes('./w:tc', $ns)) {
                $tag = if ($index -eq 0) { 'th' } else { 'td' }
                [void]$html.Append("<$tag>$(Encode-Html (Node-Text $cell))</$tag>")
            }
            [void]$html.Append('</tr>')
            $index++
        }
        [void]$html.Append('</table>')
    }
}
[void]$html.Append('</body></html>')
$htmlPath = Join-Path $PSScriptRoot '..\deploy\EduCore_solution_source.html'
[IO.File]::WriteAllText($htmlPath, $html.ToString(), [Text.UTF8Encoding]::new($true))
$word = New-Object -ComObject Word.Application
$word.Visible = $false
$word.DisplayAlerts = 0
try {
    $opened = $word.Documents.Open($htmlPath, $false, $true)
    try {
        $opened.SaveAs2($Destination, 16)
        $opened.ExportAsFixedFormat($Pdf, 17)
        $pages = $opened.ComputeStatistics(2)
        Write-Output "Word saved DOCX and PDF; pages=$pages"
    } finally { $opened.Close(0) }
} finally { $word.Quit() }
