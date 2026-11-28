param([switch]$Build, [switch]$Launch, [switch]$SoftwareRendering)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
# Reuse existing native dependencies because disk space is limited. This is a local review output, never an installed copy.
$taskOutput = Join-Path $taskRoot '.tmp/trex-independent-visual-build'
$taskHome = Join-Path $taskRoot '.tmp/trex-reset-review/home'
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop)) {
    & $taskSdk build (Join-Path $taskRoot 'src/Trex.Desktop/Trex.Desktop.csproj') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" "-p:TrexReviewProfile=$taskHome" '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex reset review build failed.' }
}
New-Item -ItemType Directory -Path $taskHome -Force | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'settings.json'))) {
    [ordered]@{schema_version=8;first_run_complete=$true;check_for_updates=$false;enabled_agents=@('codex','claude-code');workspace_panel_open=$true;workspace_panel_width=420;workspace_utility='Activity';notifications=@{enabled=$false};theme='system'} |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $taskHome 'settings.json') -Encoding utf8
}
$taskSaved = @{}
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME','DOTNET_ROOT')) { $taskSaved[$taskName] = [Environment]::GetEnvironmentVariable($taskName,'Process') }
try {
    $env:TREX_HOME=$taskHome; $env:TIREX_HOME=$taskHome; $env:TREX_HOME=$taskHome; $env:DOTNET_ROOT=Split-Path $taskSdk -Parent
    Write-Host "Executable: $taskDesktop"
    Write-Host "Isolated profile: $taskHome"
    if ($Launch) {
        $taskStart = @{FilePath=$taskDesktop;WorkingDirectory=$taskRoot;WindowStyle='Normal';PassThru=$true}
        if ($SoftwareRendering) { $taskStart.ArgumentList=@('--software-rendering') }
        Start-Process @taskStart | Select-Object Id,Path
    }
}
finally { foreach ($taskName in $taskSaved.Keys) { [Environment]::SetEnvironmentVariable($taskName,$taskSaved[$taskName],'Process') } }
