[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$InstallRoot,
    [Parameter(Mandatory = $true)][string]$ProfileRoot
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Trex-RC.Common.ps1')
$installPath = Assert-RcNoReparseAncestors $InstallRoot
$profilePath = Assert-RcNoReparseAncestors $ProfileRoot
Assert-RcDisjointPaths $installPath $profilePath 'Install and profile'
if (-not (Test-Path -LiteralPath $installPath -PathType Container)) { throw 'Install root does not exist; no files removed.' }
Get-RcManifest $installPath | Out-Null
Assert-RcMarker $installPath $profilePath | Out-Null
Remove-RcOwnedTree $installPath $profilePath
Write-Host "T-Rex payload removed. Profile remains in $profilePath."
