[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Trex-RC.Common.ps1')
$installPath = Assert-RcNoReparseAncestors $PSScriptRoot
$manifest = Get-RcManifest $installPath
$markerPath = Join-Path $installPath '.trex-rc-owned.json'
if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) { throw 'T-Rex RC ownership marker missing.' }
$marker = Get-Content -LiteralPath (Assert-RcNoReparseAncestors $markerPath) -Raw | ConvertFrom-Json
$profilePath = Get-RcFullPath ([string]$marker.profileRoot)
if ($marker.product -ne 'T-Rex' -or $marker.channel -ne 'private-review' -or (Get-RcFullPath ([string]$marker.installRoot)) -ne $installPath) {
    throw 'T-Rex RC ownership marker mismatch.'
}
Assert-RcDisjointPaths $installPath $profilePath 'Install and profile'
Assert-RcNoReparseAncestors $profilePath | Out-Null
New-Item -ItemType Directory -Path $profilePath -Force | Out-Null
$exe = Join-Path $installPath ([string]$manifest.entrypoint)
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Application executable missing from RC install.' }
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.WorkingDirectory = $installPath
$start.UseShellExecute = $false
$start.EnvironmentVariables['TREX_PORTABLE_HOME'] = $profilePath
$process = [Diagnostics.Process]::Start($start)
if ($null -eq $process) { throw 'T-Rex RC process did not start.' }
Write-Host "Started T-Rex from $installPath with isolated profile $profilePath."
