param([switch]$Build, [switch]$Semantic, [switch]$SeedOnly)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskDesktop = Join-Path $taskRoot 'src/Trex.Desktop/bin/Debug/net10.0/T-Rex.exe'
$taskCli = Join-Path $taskRoot 'src/Trex.Cli/bin/Debug/net10.0/trex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop)) {
    & $taskSdk build (Join-Path $taskRoot 'Trex.slnx') --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Review build failed.' }
}
$taskHome = Join-Path $taskRoot '.tmp/memory-phase2-review'
$taskProject = Join-Path $taskRoot 'fixtures/memory/demo-project'
$taskOldHome = $env:TREX_HOME
$taskOldTirexHome = $env:TIREX_HOME
$taskOldDotnet = $env:DOTNET_ROOT
try {
    $env:TREX_HOME = $taskHome
    $env:TIREX_HOME = $taskHome
    $env:DOTNET_ROOT = Split-Path $taskSdk -Parent
    & $taskCli memory demo --project $taskProject
    if ($LASTEXITCODE -ne 0) { throw 'Could not seed isolated review profile.' }
    & $taskCli memory code-index --project $taskProject
    if ($LASTEXITCODE -ne 0) { throw 'Could not index demo code.' }
    $taskSettingsPath = Join-Path $taskHome 'settings.json'
    if (-not (Test-Path -LiteralPath $taskSettingsPath)) {
        @{ first_run_complete = $true; check_for_updates = $false; last_project = $taskProject } |
            ConvertTo-Json | Set-Content -LiteralPath $taskSettingsPath -Encoding utf8
    }
    if ($Semantic) {
        $taskBundle = Join-Path $taskRoot '.tmp/model-evaluation/minilm'
        if (-not (Test-Path -LiteralPath (Join-Path $taskBundle 'embedding.json'))) { throw 'Optional local evaluation bundle is unavailable.' }
        & $taskCli memory semantic-index --project $taskProject --bundle $taskBundle
        if ($LASTEXITCODE -ne 0) { throw 'Could not build semantic demo index.' }
        Write-Host "Optional experimental bundle: $taskBundle"
        Write-Host 'Choose this embedding.json in Memory > Overview to enable it in the desktop review profile.'
    }
    Write-Host "DEBUG review build: $taskDesktop"
    Write-Host "Isolated TREX_HOME: $taskHome"
    Write-Host "Demo project: $taskProject"
    Write-Host 'Open the demo project, then Memory. Installed T-Rex data is not used.'
    if (-not $SeedOnly) { Start-Process -FilePath $taskDesktop -WorkingDirectory $taskRoot }
}
finally {
    $env:TREX_HOME = $taskOldHome
    $env:TIREX_HOME = $taskOldTirexHome
    $env:DOTNET_ROOT = $taskOldDotnet
}
