param([switch]$Build, [switch]$SeedOnly, [switch]$FirstRun, [switch]$SoftwareRendering, [string]$ReviewId = '20261026-intelligence-v2')
$ErrorActionPreference = 'Stop'
if ($ReviewId -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,70}$') { throw 'Use a short alphanumeric review ID.' }
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskOutput = Join-Path $taskRoot '.tmp/trex-intelligence-review-v2-build'
$taskHome = Join-Path $taskRoot ".tmp/trex-control-review-$ReviewId/home"
$taskProject = Join-Path $taskRoot ".tmp/trex-control-review-$ReviewId/projects/coding"
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
$taskCli = Join-Path $taskOutput 'Trex.Cli/Debug/net10.0/trex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop) -or -not (Test-Path -LiteralPath $taskCli)) {
    & $taskSdk build (Join-Path $taskRoot 'Trex.slnx') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" "-p:TrexReviewProfile=$taskHome" '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex review build failed.' }
}
$taskPrevious = @{}
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME','DOTNET_ROOT')) { $taskPrevious[$taskName] = [Environment]::GetEnvironmentVariable($taskName,'Process') }
try {
    $env:TREX_HOME = $taskHome; $env:TIREX_HOME = $taskHome; $env:TREX_HOME = $taskHome; $env:DOTNET_ROOT = Split-Path $taskSdk -Parent
    if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'intelligence-review-fixtures.json'))) {
        New-Item -ItemType Directory -Path $taskProject -Force | Out-Null
        & $taskCli memory intelligence-demo --project $taskProject
        if ($LASTEXITCODE -ne 0) { throw 'Could not seed synthetic T-Rex review examples.' }
    }
    if ($FirstRun) {
        $taskSettingsPath = Join-Path $taskHome 'settings.json'
        $taskSettings = Get-Content -LiteralPath $taskSettingsPath -Raw | ConvertFrom-Json
        $taskSettings | Add-Member -NotePropertyName first_run_complete -NotePropertyValue $false -Force
        $taskSettings | ConvertTo-Json -Depth 60 | Set-Content -LiteralPath $taskSettingsPath -Encoding utf8
    }
    Write-Host "Executable: $taskDesktop"
    Write-Host "Isolated TREX_HOME: $taskHome"
    Write-Host 'Synthetic examples only; no AI ran. Installed copies and previous profiles remain untouched.'
    if (-not $SeedOnly) {
        $taskStartedAt = [DateTimeOffset]::UtcNow
        $taskArguments = if ($SoftwareRendering) { @('--software-rendering') } else { @() }
        $taskLaunch = @{ FilePath=$taskDesktop; WorkingDirectory=$taskRoot; WindowStyle='Normal'; PassThru=$true }
        if ($taskArguments.Count) { $taskLaunch.ArgumentList=$taskArguments }
        $taskChild = Start-Process @taskLaunch
        $taskDeadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
        $taskLifecycle = Join-Path $taskHome 'logs/desktop-lifecycle.jsonl'
        $taskReady = $null
        while ([DateTimeOffset]::UtcNow -lt $taskDeadline) {
            if (Test-Path -LiteralPath $taskLifecycle) {
                $taskRecords = Get-Content -LiteralPath $taskLifecycle -Tail 30 | ForEach-Object {
                    try { $_ | ConvertFrom-Json } catch { }
                } | Where-Object { [DateTimeOffset]$_.at -ge $taskStartedAt }
                $taskFailure = $taskRecords | Where-Object { $_.state -in @('startup_failed','activation_failed') } | Select-Object -Last 1
                if ($taskFailure) { throw "T-Rex startup failed: $($taskFailure.detail). Log: $taskLifecycle" }
                foreach ($taskRecord in @($taskRecords | Where-Object { $_.state -in @('window_opened','window_activated') })) {
                    $taskCandidate = Get-Process -Id $taskRecord.pid -ErrorAction SilentlyContinue
                    if ($taskCandidate -and $taskCandidate.Path -eq $taskDesktop -and $taskCandidate.MainWindowHandle -ne [IntPtr]::Zero -and $taskCandidate.Responding) {
                        Start-Sleep -Milliseconds 500
                        $taskCandidate.Refresh()
                        if (-not $taskCandidate.HasExited -and $taskCandidate.MainWindowHandle -ne [IntPtr]::Zero -and $taskCandidate.Responding) { $taskReady=$taskCandidate; break }
                    }
                }
                if ($taskReady) { break }
            }
            $taskChild.Refresh()
            if ($taskChild.HasExited -and $taskChild.ExitCode -ne 0) { throw "T-Rex exited with code $($taskChild.ExitCode). Inspect $taskLifecycle" }
            Start-Sleep -Milliseconds 200
        }
        if (-not $taskReady) { throw "No responsive review window was confirmed. A process ID is insufficient. Run this launcher on the interactive desktop; inspect $taskLifecycle" }
        $taskReady | Select-Object Id,Path,MainWindowTitle,Responding
    }
}
finally { foreach ($taskName in $taskPrevious.Keys) { [Environment]::SetEnvironmentVariable($taskName,$taskPrevious[$taskName],'Process') } }







