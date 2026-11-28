param(
    [string]$OutputDirectory,
    [string]$SourcePath
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$repoRoot = Split-Path $PSScriptRoot -Parent
$assetDirectory = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repoRoot 'src/Trex.Desktop/Assets' }
$sourceFile = if ($SourcePath) { [IO.Path]::GetFullPath($SourcePath) } else { Join-Path $assetDirectory 'trex-source.png' }
if (!(Test-Path -LiteralPath $sourceFile -PathType Leaf)) { throw "Source image not found: $sourceFile" }
[IO.Directory]::CreateDirectory($assetDirectory) | Out-Null
$sourceHash = (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash
$sourceImage = [Drawing.Bitmap]::new($sourceFile)
try {
    if ($sourceImage.Width -ne $sourceImage.Height) { throw "Source image must be square; found $($sourceImage.Width)x$($sourceImage.Height)." }
    $sourceSize = $sourceImage.Width
    $sourceFormat = if ([IO.Path]::GetExtension($sourceFile).ToLowerInvariant() -in @('.jpg','.jpeg')) { 'image/jpeg' } else { 'image/png' }
    $sourceBytes = [IO.File]::ReadAllBytes($sourceFile)
    $dataUri = "data:$sourceFormat;base64,$([Convert]::ToBase64String($sourceBytes))"
    $sizes = @(16,24,32,48,64,128,256,512)
    $pngs = [Collections.Generic.List[byte[]]]::new()
    foreach ($family in @('trex','trex-light','trex-dark')) {
        foreach ($size in $sizes) {
            $bitmap = [Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            try {
                $graphics.Clear([Drawing.Color]::Transparent)
                $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $graphics.DrawImage($sourceImage,0,0,$size,$size)
                $stream = [IO.MemoryStream]::new()
                try {
                    $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
                    $bytes = $stream.ToArray()
                    [IO.File]::WriteAllBytes((Join-Path $assetDirectory "$family-$size.png"),$bytes)
                    if ($family -eq 'trex' -and $size -le 256) { $pngs.Add($bytes) }
                } finally { $stream.Dispose() }
            } finally { $graphics.Dispose(); $bitmap.Dispose() }
        }
    }
    foreach ($svgName in @('trex.svg','trex-small.svg','trex-light.svg','trex-dark.svg','trex-mono.svg')) {
        $svg = "<svg xmlns=`"http://www.w3.org/2000/svg`" viewBox=`"0 0 $sourceSize $sourceSize`"><image width=`"$sourceSize`" height=`"$sourceSize`" href=`"$dataUri`"/></svg>`n"
        [IO.File]::WriteAllText((Join-Path $assetDirectory $svgName),$svg,[Text.UTF8Encoding]::new($false))
    }
    $iconStream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($iconStream)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$pngs.Count)
        $offset = 6 + 16*$pngs.Count
        foreach ($i in 0..($pngs.Count-1)) {
            $size = $sizes[$i]
            $dimension = if ($size -eq 256) { 0 } else { $size }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$pngs[$i].Length); $writer.Write([uint32]$offset)
            $offset += $pngs[$i].Length
        }
        foreach ($png in $pngs) { $writer.Write([byte[]]$png) }
        [IO.File]::WriteAllBytes((Join-Path $assetDirectory 'trex.ico'),$iconStream.ToArray())
    } finally { $writer.Dispose(); $iconStream.Dispose() }
    $stamp = "Source: $([IO.Path]::GetFileName($sourceFile))`nSHA-256: $sourceHash`nDimensions: ${sourceSize}x${sourceSize}`nGeneration: uniform resize with source alpha preserved; no crop, stretch, recolor, or drawing.`n"
    [IO.File]::WriteAllText((Join-Path $assetDirectory 'trex-source.sha256.txt'),$stamp,[Text.UTF8Encoding]::new($false))
    Write-Output "Generated 24 PNGs, five SVG wrappers, and multi-size ICO from $sourceFile (SHA-256 $sourceHash)."
} finally { $sourceImage.Dispose() }
