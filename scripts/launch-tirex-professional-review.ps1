param([switch]$Build, [switch]$SeedOnly, [switch]$FirstRun)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskOutput = Join-Path $taskRoot '.tmp/tirex-professional-build'
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
$taskCli = Join-Path $taskOutput 'Trex.Cli/Debug/net10.0/trex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop) -or -not (Test-Path -LiteralPath $taskCli)) {
    & $taskSdk build (Join-Path $taskRoot 'Trex.slnx') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Professional review build failed. Existing installed and prior review copies are unchanged.' }
}
$taskHome = Join-Path $taskRoot '.tmp/tirex-professional-review/home'
$taskProject = Join-Path $taskRoot '.tmp/tirex-professional-review/projects/coding'
$taskOldTirex = $env:TIREX_HOME; $taskOldLegacy = $env:TREX_HOME; $taskOldDotnet = $env:DOTNET_ROOT
try {
    $env:TIREX_HOME = $taskHome; $env:TREX_HOME = $taskHome; $env:DOTNET_ROOT = Split-Path $taskSdk -Parent
    if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'professional-review-fixtures.json'))) {
        New-Item -ItemType Directory -Path $taskProject -Force | Out-Null
        & $taskCli memory professional-demo --project $taskProject
        if ($LASTEXITCODE -ne 0) { throw 'Could not seed synthetic professional review examples.' }
    }
    if ($FirstRun) {
        $taskSettingsPath = Join-Path $taskHome 'settings.json'
        $taskSettings = Get-Content -LiteralPath $taskSettingsPath -Raw | ConvertFrom-Json
        $taskSettings | Add-Member -NotePropertyName first_run_complete -NotePropertyValue $false -Force
        $taskSettings | ConvertTo-Json -Depth 60 | Set-Content -LiteralPath $taskSettingsPath -Encoding utf8
    }
    Write-Host "Executable: $taskDesktop"
    Write-Host "Isolated TIREX_HOME: $taskHome"
    Write-Host 'Synthetic examples only; no AI ran. Previous profiles and installed copies remain untouched.'
    if (-not $SeedOnly) { Start-Process -FilePath $taskDesktop -WorkingDirectory $taskRoot -WindowStyle Hidden }
}
finally { $env:TIREX_HOME = $taskOldTirex; $env:TREX_HOME = $taskOldLegacy; $env:DOTNET_ROOT = $taskOldDotnet }
