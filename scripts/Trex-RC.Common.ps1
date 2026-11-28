function Get-RcFullPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'A full path is required.' }
    $full = [IO.Path]::GetFullPath($Path)
    $volumeRoot = [IO.Path]::GetPathRoot($full)
    if ($full.Length -gt $volumeRoot.Length) { $full = $full.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) }
    return $full
}

function Get-RcRelativeFile([string]$Root, [string]$File) {
    # Windows PowerShell 5.1 has no Path.GetRelativePath. Keep lifecycle
    # scripts usable without installing a second PowerShell runtime.
    $prefix = (Get-RcFullPath $Root).TrimEnd('\') + '\'
    $full = Get-RcFullPath $File
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'File escaped the package root.' }
    return $full.Substring($prefix.Length).Replace('\', '/')
}

function Assert-RcNoReparseAncestors([string]$Path) {
    $full = Get-RcFullPath $Path
    $cursor = $full
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point rejected: $cursor" }
        }
        $parent = [IO.Directory]::GetParent($cursor)
        if ($null -eq $parent -or $parent.FullName -eq $cursor) { break }
        $cursor = $parent.FullName
    }
    return $full
}

function Assert-RcDisjointPaths([string]$First, [string]$Second, [string]$Label) {
    $a = (Get-RcFullPath $First).TrimEnd('\') + '\'
    $b = (Get-RcFullPath $Second).TrimEnd('\') + '\'
    if ($a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Label paths must not overlap."
    }
}

function Get-RcManifest([string]$PackageRoot) {
    $root = Assert-RcNoReparseAncestors $PackageRoot
    $manifestPath = Join-Path $root 'trex-rc-manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "RC manifest missing: $manifestPath" }
    Assert-RcNoReparseAncestors $manifestPath | Out-Null
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $recognizedHost = ($manifest.product -eq 'T-Rex' -and $manifest.entrypoint -eq 'Trex.exe') -or
        ($manifest.product -eq 'T-Rex' -and $manifest.entrypoint -eq 'T-Rex.exe')
    if (-not $recognizedHost -or $manifest.channel -ne 'private-review' -or $manifest.runtime -ne 'win-x64') {
        throw 'RC manifest identity or runtime mismatch.'
    }
    if (-not $manifest.files -or $manifest.files.Count -lt 1) { throw 'RC manifest has no file inventory.' }
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.files) {
        $relative = [string]$entry.path
        if ([string]::IsNullOrWhiteSpace($relative) -or $relative -notmatch '^[A-Za-z0-9._/-]+$' -or $relative.Contains('\') -or [IO.Path]::IsPathRooted($relative) -or $relative.Split('/') -contains '..' -or $relative.Split('/') -contains '.') { throw "Unsafe manifest path: $relative" }
        if (-not $expected.Add($relative)) { throw "Duplicate manifest path: $relative" }
        if ($entry.size -lt 0 -or [string]$entry.sha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw "Invalid manifest size or hash: $relative" }
        $filePath = Join-Path $root ($relative -replace '/', [IO.Path]::DirectorySeparatorChar)
        if (-not (Test-Path -LiteralPath $filePath -PathType Leaf)) { throw "Manifest file missing: $relative" }
        Assert-RcNoReparseAncestors $filePath | Out-Null
        $file = Get-Item -LiteralPath $filePath -Force
        if ($file.Length -ne [long]$entry.size) { throw "Manifest size mismatch: $relative" }
        $hash = (Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash
        if ($hash -ne [string]$entry.sha256) { throw "Manifest SHA-256 mismatch: $relative" }
    }
    $allDirectories = @(Get-ChildItem -LiteralPath $root -Directory -Recurse -Force)
    foreach ($directory in $allDirectories) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point directory rejected: $($directory.FullName)" }
    }
    $actual = @(Get-ChildItem -LiteralPath $root -File -Recurse -Force | Where-Object { $_.FullName -notin @($manifestPath, (Join-Path $root '.trex-rc-owned.json')) })
    foreach ($file in $actual) {
        Assert-RcNoReparseAncestors $file.FullName | Out-Null
        $relative = Get-RcRelativeFile $root $file.FullName
        if (-not $expected.Contains($relative)) { throw "Unlisted package file: $relative" }
    }
    if ($actual.Count -ne $expected.Count) { throw 'RC package inventory does not match manifest.' }
    return $manifest
}

function Assert-RcMarker([string]$InstallRoot, [string]$ProfileRoot) {
    $install = Get-RcFullPath $InstallRoot
    $profile = Get-RcFullPath $ProfileRoot
    $markerPath = Join-Path $install '.trex-rc-owned.json'
    if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) { throw 'RC ownership marker missing; preserving directory.' }
    Assert-RcNoReparseAncestors $markerPath | Out-Null
    $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
    if ($marker.product -ne 'T-Rex' -or $marker.channel -ne 'private-review' -or
        (Get-RcFullPath ([string]$marker.installRoot)) -ne $install -or
        (Get-RcFullPath ([string]$marker.profileRoot)) -ne $profile) {
        throw 'RC ownership marker identity or path mismatch; preserving directory.'
    }
    return $marker
}

function Remove-RcOwnedTree([string]$Path, [string]$ProfileRoot) {
    $full = Assert-RcNoReparseAncestors $Path
    $manifest = Get-RcManifest $full
    Assert-RcMarker $full $ProfileRoot | Out-Null
    Remove-Item -LiteralPath (Join-Path $full 'trex-rc-manifest.json') -Force
    Remove-Item -LiteralPath (Join-Path $full '.trex-rc-owned.json') -Force
    foreach ($entry in $manifest.files) {
        $file = Join-Path $full ($entry.path -replace '/', [IO.Path]::DirectorySeparatorChar)
        Remove-Item -LiteralPath $file -Force
    }
    $directories = @(Get-ChildItem -LiteralPath $full -Directory -Recurse -Force | Sort-Object { $_.FullName.Length } -Descending)
    foreach ($directory in $directories) { Remove-Item -LiteralPath $directory.FullName -Force }
    Remove-Item -LiteralPath $full -Force
}
