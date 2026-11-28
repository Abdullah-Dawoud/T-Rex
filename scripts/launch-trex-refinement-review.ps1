param([switch]$Build, [switch]$SeedOnly, [switch]$FirstRun, [string]$ReviewId = '20261025-refinement-v2')
$ErrorActionPreference = 'Stop'
if ($ReviewId -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,70}$') { throw 'Use a short alphanumeric review ID.' }
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskOutput = Join-Path $taskRoot '.tmp/trex-refinement-build'
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
$taskCli = Join-Path $taskOutput 'Trex.Cli/Debug/net10.0/trex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop) -or -not (Test-Path -LiteralPath $taskCli)) {
    & $taskSdk build (Join-Path $taskRoot 'Trex.slnx') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex review build failed.' }
}
$taskHome = Join-Path $taskRoot ".tmp/trex-control-review-$ReviewId/home"
$taskProject = Join-Path $taskRoot ".tmp/trex-control-review-$ReviewId/projects/coding"
$taskPrevious = @{}
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME','DOTNET_ROOT')) { $taskPrevious[$taskName] = [Environment]::GetEnvironmentVariable($taskName,'Process') }
try {
    $env:TREX_HOME = $taskHome; $env:TIREX_HOME = $taskHome; $env:TREX_HOME = $taskHome; $env:DOTNET_ROOT = Split-Path $taskSdk -Parent
    if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'professional-review-fixtures.json'))) {
        New-Item -ItemType Directory -Path $taskProject -Force | Out-Null
        & $taskCli memory professional-demo --project $taskProject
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
    if (-not $SeedOnly) { Start-Process -FilePath $taskDesktop -WorkingDirectory $taskRoot -WindowStyle Hidden -PassThru | Select-Object Id,Path }
}
finally { foreach ($taskName in $taskPrevious.Keys) { [Environment]::SetEnvironmentVariable($taskName,$taskPrevious[$taskName],'Process') } }


