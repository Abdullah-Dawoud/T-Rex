[CmdletBinding()]
param(
    [string]$PackageRoot = $PSScriptRoot,
    [Parameter(Mandatory = $true)][string]$InstallRoot,
    [Parameter(Mandatory = $true)][string]$ProfileRoot
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Trex-RC.Common.ps1')
$packagePath = Assert-RcNoReparseAncestors $PackageRoot
$installPath = Assert-RcNoReparseAncestors $InstallRoot
$profilePath = Assert-RcNoReparseAncestors $ProfileRoot
Assert-RcDisjointPaths $packagePath $installPath 'Package and install'
Assert-RcDisjointPaths $packagePath $profilePath 'Package and profile'
Assert-RcDisjointPaths $installPath $profilePath 'Install and profile'
$manifest = Get-RcManifest $packagePath
if (Test-Path -LiteralPath $profilePath -PathType Leaf) { throw 'Profile root is a file; preserving it.' }
if (Test-Path -LiteralPath $installPath -PathType Leaf) { throw 'Install root is a file; preserving it.' }
$hadInstall = Test-Path -LiteralPath $installPath
if ($hadInstall) {
    Get-RcManifest $installPath | Out-Null
    Assert-RcMarker $installPath $profilePath | Out-Null
}
$installParent = [IO.Directory]::GetParent($installPath).FullName
New-Item -ItemType Directory -Path $installParent, $profilePath -Force | Out-Null
Assert-RcNoReparseAncestors $installParent | Out-Null
Assert-RcNoReparseAncestors $profilePath | Out-Null

$id = [Guid]::NewGuid().ToString('N')
$stage = "$installPath.trex-stage-$id"
$backup = "$installPath.trex-backup-$id"
if ((Test-Path -LiteralPath $stage) -or (Test-Path -LiteralPath $backup)) { throw 'Unique staging path unexpectedly exists; preserving it.' }
New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
try {
    foreach ($entry in $manifest.files) {
        $relative = [string]$entry.path
        $source = Join-Path $packagePath ($relative -replace '/', [IO.Path]::DirectorySeparatorChar)
        $destination = Join-Path $stage ($relative -replace '/', [IO.Path]::DirectorySeparatorChar)
        New-Item -ItemType Directory -Path ([IO.Directory]::GetParent($destination).FullName) -Force | Out-Null
        Copy-Item -LiteralPath $source -Destination $destination
    }
    Copy-Item -LiteralPath (Join-Path $packagePath 'trex-rc-manifest.json') -Destination $stage
    $marker = [ordered]@{ product = 'T-Rex'; channel = 'private-review'; installRoot = $installPath; profileRoot = $profilePath; installedUtc = [DateTime]::UtcNow.ToString('o') }
    $marker | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage '.trex-rc-owned.json') -Encoding utf8
    Get-RcManifest $stage | Out-Null
    $stageMarkerPath = Join-Path $stage '.trex-rc-owned.json'
    $stageMarker = Get-Content -LiteralPath $stageMarkerPath -Raw | ConvertFrom-Json
    if ($stageMarker.product -ne 'T-Rex' -or $stageMarker.channel -ne 'private-review' -or
        (Get-RcFullPath $stageMarker.installRoot) -ne $installPath -or (Get-RcFullPath $stageMarker.profileRoot) -ne $profilePath) {
        throw 'Staged RC ownership marker mismatch.'
    }

    if ($hadInstall) {
        Move-Item -LiteralPath $installPath -Destination $backup
        $backupMarkerPath = Join-Path $backup '.trex-rc-owned.json'
        $backupMarker = Get-Content -LiteralPath $backupMarkerPath -Raw | ConvertFrom-Json
        $backupMarker.installRoot = $backup
        $backupMarker | ConvertTo-Json | Set-Content -LiteralPath $backupMarkerPath -Encoding utf8
    }
    try { Move-Item -LiteralPath $stage -Destination $installPath }
    catch {
        if ($hadInstall -and (Test-Path -LiteralPath $backup)) {
            $restoreMarkerPath = Join-Path $backup '.trex-rc-owned.json'
            $restoreMarker = Get-Content -LiteralPath $restoreMarkerPath -Raw | ConvertFrom-Json
            $restoreMarker.installRoot = $installPath
            $restoreMarker | ConvertTo-Json | Set-Content -LiteralPath $restoreMarkerPath -Encoding utf8
            Move-Item -LiteralPath $backup -Destination $installPath
        }
        if (Test-Path -LiteralPath $stage) {
            $stageMarkerPath = Join-Path $stage '.trex-rc-owned.json'
            $stageMarker = Get-Content -LiteralPath $stageMarkerPath -Raw | ConvertFrom-Json
            $stageMarker.installRoot = $stage
            $stageMarker | ConvertTo-Json | Set-Content -LiteralPath $stageMarkerPath -Encoding utf8
        }
        throw
    }
    if ($hadInstall) { Remove-RcOwnedTree $backup $profilePath }
}
catch {
    if (Test-Path -LiteralPath $stage) {
        $stageMarkerPath = Join-Path $stage '.trex-rc-owned.json'
        if (Test-Path -LiteralPath $stageMarkerPath) {
            $stageMarker = Get-Content -LiteralPath $stageMarkerPath -Raw | ConvertFrom-Json
            $stageMarker.installRoot = $stage
            $stageMarker | ConvertTo-Json | Set-Content -LiteralPath $stageMarkerPath -Encoding utf8
            Remove-RcOwnedTree $stage $profilePath
        }
    }
    throw
}
Write-Host "T-Rex private portable package installed in $installPath. Profile remains in $profilePath."
