param([string]$Path = (Split-Path $PSScriptRoot -Parent), [long]$MinimumFreeBytes = 1GB)
$ErrorActionPreference = 'Stop'
if ($MinimumFreeBytes -lt 0) { throw 'MinimumFreeBytes cannot be negative.' }
$taskResolved = [IO.Path]::GetFullPath($Path)
$taskDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($taskResolved))
if (-not $taskDrive.IsReady) { throw 'Build storage could not be checked. No build was started.' }
if ($taskDrive.AvailableFreeSpace -lt $MinimumFreeBytes) {
    throw ('Insufficient build storage: {0:N0} bytes available; {1:N0} required. Run Manage-TrexStorage.ps1 -DryRun, review its manifest, then explicitly approve cleanup. Reuse the canonical review/test outputs.' -f $taskDrive.AvailableFreeSpace,$MinimumFreeBytes)
}
