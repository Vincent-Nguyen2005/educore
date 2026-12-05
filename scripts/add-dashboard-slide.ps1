param(
    [string]$Presentation = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Slide_2026-12-05.pptx'),
    [string]$Screenshot = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Admin_Load_Panel_2026-12-05.png'),
    [string]$Pdf = (Join-Path $PSScriptRoot '..\deliverables\EduCore_Slide_2026-12-05.pdf')
)
$ErrorActionPreference = 'Stop'
$pptPath = (Resolve-Path -LiteralPath $Presentation).Path
$imagePath = (Resolve-Path -LiteralPath $Screenshot).Path
$powerpoint = New-Object -ComObject PowerPoint.Application
try {
    $deck = $powerpoint.Presentations.Open($pptPath, 0, 0, 0)
    try {
        if ($deck.Slides.Count -ne 18) { throw "Expected 18 slides before inserting demo, got $($deck.Slides.Count)" }
        $width = [double]$deck.PageSetup.SlideWidth
        $height = [double]$deck.PageSetup.SlideHeight
        $slide = $deck.Slides.Add(18, 12) # ppLayoutBlank; closing slide becomes 19.
        $title = $slide.Shapes.AddTextbox(1, $width * 0.045, $height * 0.035, $width * 0.91, $height * 0.11)
        $title.TextFrame.TextRange.Text = 'Demo admin: 8.000 lượt / 5 giây chưa đạt'
        $title.TextFrame.TextRange.Font.Name = 'Arial'
        $title.TextFrame.TextRange.Font.Size = 27
        $title.TextFrame.TextRange.Font.Bold = -1
        $title.TextFrame.TextRange.Font.Color.RGB = 0x231B17
        $imageWidth = $width * 0.91
        $imageHeight = $imageWidth * 466.0 / 934.0
        $maxHeight = $height * 0.77
        if ($imageHeight -gt $maxHeight) { $imageHeight = $maxHeight; $imageWidth = $imageHeight * 934.0 / 466.0 }
        $x = ($width - $imageWidth) / 2
        $y = $height * 0.18
        [void]$slide.Shapes.AddPicture($imagePath, 0, -1, $x, $y, $imageWidth, $imageHeight)
        foreach ($shape in $deck.Slides.Item(19).Shapes) {
            if ($shape.HasTextFrame -and $shape.TextFrame.HasText -and $shape.TextFrame.TextRange.Text.Trim() -eq '18') {
                $shape.TextFrame.TextRange.Text = '19'
            }
        }
        $deck.Save()
        $deck.SaveAs($Pdf, 32)
        $slide.Export((Join-Path (Split-Path -Parent $pptPath) 'slide18-preview.png'), 'PNG', 1280, 720)
        Write-Output "Saved $($deck.Slides.Count) slides with admin load screenshot."
    } finally { $deck.Close() }
} finally { $powerpoint.Quit() }
