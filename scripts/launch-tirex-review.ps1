param([switch]$Build, [switch]$SeedOnly, [switch]$FirstRun, [switch]$Semantic)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskDesktop = Join-Path $taskRoot 'src/Trex.Desktop/bin/Debug/net10.0/T-Rex.exe'
$taskCli = Join-Path $taskRoot 'src/Trex.Cli/bin/Debug/net10.0/trex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop)) {
    & $taskSdk build (Join-Path $taskRoot 'Trex.slnx') --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex Debug build failed.' }
}
$taskHome = Join-Path $taskRoot '.tmp/tirex-review/home'
$taskProject = Join-Path $taskRoot 'fixtures/memory/demo-project'
$taskOldLegacy = $env:TREX_HOME
$taskOldTirex = $env:TIREX_HOME
$taskOldDotnet = $env:DOTNET_ROOT
try {
    $env:TIREX_HOME = $taskHome
    $env:TREX_HOME = $taskHome
    $env:DOTNET_ROOT = Split-Path $taskSdk -Parent
    $taskMarker = Join-Path $taskHome 'tirex-review-seeded.txt'
    if (-not (Test-Path -LiteralPath $taskMarker)) {
        & $taskCli memory demo --project $taskProject --review-tools
        if ($LASTEXITCODE -ne 0) { throw 'Could not seed the isolated T-Rex profile.' }
        & $taskCli memory code-index --project $taskProject
        if ($LASTEXITCODE -ne 0) { throw 'Could not prepare the demo code index.' }
        'Synthetic review data only. No AI task has run.' | Set-Content -LiteralPath $taskMarker -Encoding utf8
    }
    $taskSettingsPath = Join-Path $taskHome 'settings.json'
    if (-not (Test-Path -LiteralPath $taskSettingsPath)) {
        @{ first_run_complete = (-not $FirstRun); check_for_updates = $false; last_project = $taskProject } |
            ConvertTo-Json | Set-Content -LiteralPath $taskSettingsPath -Encoding utf8
    }
    elseif ($FirstRun) {
        $taskSettings = Get-Content -LiteralPath $taskSettingsPath -Raw | ConvertFrom-Json
        $taskSettings | Add-Member -NotePropertyName first_run_complete -NotePropertyValue $false -Force
        $taskSettings | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath $taskSettingsPath -Encoding utf8
    }
    if ($Semantic) {
        $taskBundle = Join-Path $taskRoot '.tmp/model-evaluation/minilm'
        if (-not (Test-Path -LiteralPath (Join-Path $taskBundle 'embedding.json'))) { throw 'The optional local evaluation model is unavailable.' }
        & $taskCli memory semantic-index --project $taskProject --bundle $taskBundle
        if ($LASTEXITCODE -ne 0) { throw 'Could not prepare optional semantic search.' }
        Write-Host "Optional experimental model: $taskBundle"
        Write-Host 'Choose embedding.json in Memory > Advanced > Overview to enable this model.'
    }
    Write-Host 'T-Rex 2.5.5 product review · DEBUG · not installed'
    Write-Host "Executable: $taskDesktop"
    Write-Host "Isolated TIREX_HOME: $taskHome"
    Write-Host "Project: $taskProject"
    Write-Host 'Review Home, Projects, AI Team, Memory, Tools, Activity and Settings.'
    Write-Host 'Tools includes two read-only demo connections; catalog installation remains optional.'
    Write-Host 'Installed T-Rex and its profile are untouched. This script restores caller environment variables.'
    if (-not $SeedOnly) { Start-Process -FilePath $taskDesktop -WorkingDirectory $taskRoot }
}
finally {
    $env:TREX_HOME = $taskOldLegacy
    $env:TIREX_HOME = $taskOldTirex
    $env:DOTNET_ROOT = $taskOldDotnet
}
