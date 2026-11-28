param([string]$OutputDirectory)
# One geometry source drives SVG, PNG and ICO; no downloads or configuration changes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskAssets = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $taskRoot 'src/Trex.Desktop/Assets' }
[IO.Directory]::CreateDirectory($taskAssets) | Out-Null
$taskGeometry = Get-Content -LiteralPath (Join-Path $taskRoot 'src/Trex.Desktop/Assets/tirex-geometry.json') -Raw | ConvertFrom-Json
$taskSizes = @(16,24,32,48,64,128,256,512)
$taskImages = [Collections.Generic.List[byte[]]]::new()
$taskUtf8 = [Text.UTF8Encoding]::new($false)
$taskPalettes = @{
    'tirex' = @{ outline='#858585'; skull='#EEEEEE'; facet='#777777'; dark='#151515'; jaw='#B8B8B8'; tooth='#FFFFFF' }
    'tirex-dark' = @{ outline='#D8D8D8'; skull='#F4F4F4'; facet='#878787'; dark='#111111'; jaw='#B8B8B8'; tooth='#FFFFFF' }
    'tirex-light' = @{ outline='#151515'; skull='#DADADA'; facet='#707070'; dark='#111111'; jaw='#AAAAAA'; tooth='#FFFFFF' }
}
function Get-PointsText($taskShape) {
    $taskPairs = for ($taskIndex=0; $taskIndex -lt $taskShape.points.Count; $taskIndex+=2) { "$($taskShape.points[$taskIndex]),$($taskShape.points[$taskIndex+1])" }
    return $taskPairs -join ' '
}
foreach ($taskVariant in @('tirex','tirex-dark','tirex-light')) {
    $taskPalette = $taskPalettes[$taskVariant]
    $taskPaths = foreach ($taskShape in $taskGeometry.shapes) { '<polygon fill="' + $taskPalette[$taskShape.color] + '" points="' + (Get-PointsText $taskShape) + '"/>' }
    $taskSvg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" role="img"><title>T-Rex geometric tyrannosaur head</title>' + ($taskPaths -join '') + '</svg>' + "`n"
    [IO.File]::WriteAllText((Join-Path $taskAssets "$taskVariant.svg"), $taskSvg, $taskUtf8)
    foreach ($taskSize in $taskSizes) {
        $taskBitmap = [Drawing.Bitmap]::new($taskSize,$taskSize,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $taskGraphics = [Drawing.Graphics]::FromImage($taskBitmap)
        try {
            $taskGraphics.Clear([Drawing.Color]::Transparent)
            $taskGraphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $taskGraphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $taskGraphics.ScaleTransform($taskSize/256.0,$taskSize/256.0)
            foreach ($taskShape in $taskGeometry.shapes) {
                $taskPoints = [Collections.Generic.List[Drawing.PointF]]::new()
                for ($taskIndex=0; $taskIndex -lt $taskShape.points.Count; $taskIndex+=2) { $taskPoints.Add([Drawing.PointF]::new($taskShape.points[$taskIndex],$taskShape.points[$taskIndex+1])) }
                $taskBrush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($taskPalette[$taskShape.color]))
                try { $taskGraphics.FillPolygon($taskBrush,$taskPoints.ToArray()) } finally { $taskBrush.Dispose() }
            }
            $taskStream = [IO.MemoryStream]::new()
            try {
                $taskBitmap.Save($taskStream,[Drawing.Imaging.ImageFormat]::Png)
                $taskBytes = $taskStream.ToArray()
                [IO.File]::WriteAllBytes((Join-Path $taskAssets "$taskVariant-$taskSize.png"),$taskBytes)
                if ($taskVariant -eq 'tirex' -and $taskSize -le 256) { $taskImages.Add($taskBytes) }
            } finally { $taskStream.Dispose() }
        } finally { $taskGraphics.Dispose(); $taskBitmap.Dispose() }
    }
}
$taskMask = foreach ($taskShape in @($taskGeometry.shapes[0]) + @($taskGeometry.shapes | Where-Object { $_.name -in @('eye','mouth') })) {
    '<polygon fill="' + $(if ($taskShape.name -eq 'silhouette') {'white'} else {'black'}) + '" points="' + (Get-PointsText $taskShape) + '"/>'
}
$taskMono = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" role="img"><title>T-Rex monochrome head</title><defs><mask id="head">' + ($taskMask -join '') + '</mask></defs><rect width="256" height="256" fill="currentColor" mask="url(#head)"/></svg>' + "`n"
[IO.File]::WriteAllText((Join-Path $taskAssets 'tirex-mono.svg'),$taskMono,$taskUtf8)
$taskIcon = [IO.MemoryStream]::new()
$taskWriter = [IO.BinaryWriter]::new($taskIcon)
try {
    $taskWriter.Write([uint16]0); $taskWriter.Write([uint16]1); $taskWriter.Write([uint16]$taskImages.Count)
    $taskOffset = 6 + 16*$taskImages.Count
    for ($taskIndex=0; $taskIndex -lt $taskImages.Count; $taskIndex++) {
        $taskDimension = if ($taskSizes[$taskIndex] -eq 256) {0} else {$taskSizes[$taskIndex]}
        $taskWriter.Write([byte]$taskDimension); $taskWriter.Write([byte]$taskDimension)
        $taskWriter.Write([uint16]0); $taskWriter.Write([uint16]1); $taskWriter.Write([uint16]32)
        $taskWriter.Write([uint32]$taskImages[$taskIndex].Length); $taskWriter.Write([uint32]$taskOffset)
        $taskOffset += $taskImages[$taskIndex].Length
    }
    foreach ($taskBytes in $taskImages) { $taskWriter.Write([byte[]]$taskBytes) }
    [IO.File]::WriteAllBytes((Join-Path $taskAssets 'tirex.ico'),$taskIcon.ToArray())
} finally { $taskWriter.Dispose(); $taskIcon.Dispose() }
Write-Output "Generated SVGs, eight PNG sizes for three variants, and seven-size ICO in $taskAssets"
