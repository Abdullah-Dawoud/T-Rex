param([switch]$CheckRunningReview)
$ErrorActionPreference = 'Stop'
$taskPassed = 0
function Assert-StorageBlocked([scriptblock]$Action, [string]$Expected) {
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -notlike $Expected) { throw }
        $script:taskPassed++; return
    }
    throw "Expected storage guard rejection: $Expected"
}
Assert-StorageBlocked { & (Join-Path $PSScriptRoot 'Test-TrexDiskSpace.ps1') -MinimumFreeBytes ([long]::MaxValue) } 'Insufficient build storage:*'
Assert-StorageBlocked { & (Join-Path $PSScriptRoot 'Manage-TrexStorage.ps1') -DryRun -Cleanup } '*mutually exclusive*'
Assert-StorageBlocked { & (Join-Path $PSScriptRoot 'Manage-TrexStorage.ps1') -Cleanup } '*explicitly approved SHA-256*'
if ($CheckRunningReview) {
    . (Join-Path $PSScriptRoot 'TrexReviewTarget.ps1')
    Assert-StorageBlocked { Assert-TrexReviewOutputIdle (Join-Path (Split-Path $PSScriptRoot -Parent) '.tmp/trex-reliability-build') } '*This review output is running*'
}
"Storage PowerShell regression checks passed: $taskPassed. No build, application or cleanup was started."
