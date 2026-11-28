param([string]$AssetDirectory, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
if (!$AssetDirectory) { $AssetDirectory = Join-Path $root 'src/Trex.Desktop/Assets' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root '.tmp/trex-brand-preview' }
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
$canvas = [Drawing.Bitmap]::new(1100,420)
$graphics = [Drawing.Graphics]::FromImage($canvas)
try {
    $graphics.Clear([Drawing.Color]::White)
    $font = [Drawing.Font]::new('Segoe UI',12)
    $brush = [Drawing.SolidBrush]::new([Drawing.Color]::Black)
    try {
        foreach ($item in @(@{ Size=16; X=40 },@{ Size=24; X=100 },@{ Size=32; X=180 },@{ Size=48; X=270 },@{ Size=64; X=370 },@{ Size=128; X=480 },@{ Size=256; X=660 })) {
            $image = [Drawing.Image]::FromFile((Join-Path $AssetDirectory "trex-light-$($item.Size).png"))
            try { $graphics.DrawImageUnscaled($image,$item.X,90) } finally { $image.Dispose() }
            $graphics.DrawString("$($item.Size) px",$font,$brush,[single]$item.X,360)
        }
    } finally { $brush.Dispose(); $font.Dispose() }
    $canvas.Save((Join-Path $OutputDirectory 'trex-mark-sizes.png'),[Drawing.Imaging.ImageFormat]::Png)
} finally { $graphics.Dispose(); $canvas.Dispose() }
Write-Output "Brand preview: $OutputDirectory"
