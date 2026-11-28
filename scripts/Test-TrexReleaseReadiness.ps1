param()
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $assetRoot = Join-Path $repoRoot 'src/Trex.Desktop/Assets'
    $source = Join-Path $assetRoot 'trex-source.png'
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Preserved brand source image is missing.' }
    $expectedHash = '6093630723E41250BE7421132FE62507B49A5853E1EFB18FFDD9C81944327102'
    $actualHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedHash) { throw 'Preserved brand source image hash does not match its recorded value.' }
    Add-Type -AssemblyName System.Drawing
    foreach ($family in @('trex','trex-light','trex-dark')) {
        foreach ($size in @(16,24,32,48,64,128,256,512)) {
            $path = Join-Path $assetRoot "$family-$size.png"
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Brand image missing: $family-$size.png" }
            $image = [Drawing.Image]::FromFile($path)
            try {
                if ($image.Width -ne $size -or $image.Height -ne $size) { throw "Unexpected dimensions: $family-$size.png" }
                if ($image.GetPixel(0,0).A -ne 0) { throw "Opaque background returned: $family-$size.png" }
            }
            finally { $image.Dispose() }
        }
    }
    $paths = @(& git ls-files --cached --others --exclude-standard)
    $sensitiveNamePattern = '(?i)(^|/)(\.env($|\.)|auth\.json$|credentials?\.json$|secrets?\.json$|[^/]*\.(pem|key|p12|pfx)$)'
    $modelNamePattern = '(?i)\.(gguf|safetensors|onnx|pt|pth|ckpt|model)$'
    $audioNamePattern = '(?i)\.(wav|flac|mp3|m4a)$'
    $sensitiveNames = @($paths | Where-Object { $_ -match $sensitiveNamePattern })
    $modelNames = @($paths | Where-Object { $_ -match $modelNamePattern })
    $audioNames = @($paths | Where-Object { $_ -match $audioNamePattern })
    Write-Output "Brand source and 24 raster dimensions verified. Filename inventory scanned: $($paths.Count) tracked or non-ignored files."
    foreach ($group in @(@{Name='Credential-like filenames';Items=$sensitiveNames},@{Name='Model-like filenames';Items=$modelNames},@{Name='Audio-like filenames';Items=$audioNames})) {
        if ($group.Items.Count -eq 0) { Write-Output "$($group.Name): none" }
        else { Write-Output "$($group.Name): $($group.Items.Count) candidate(s)"; $group.Items | ForEach-Object { Write-Output "  $_" } }
    }
    Write-Output 'This check reads names only for repository inventory. It does not inspect file contents or prove distribution rights, package contents, release safety, or runtime readiness.'
} finally { Pop-Location }
