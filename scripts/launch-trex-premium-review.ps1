param([switch]$Build, [switch]$Launch, [switch]$SoftwareRendering)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskOutput = Join-Path $taskRoot '.tmp/trex-experience-review-v1-build'
$taskHome = Join-Path $taskRoot '.tmp/trex-control-review-20261027-premium-v1/home'
$taskProject = Join-Path $taskRoot '.tmp/trex-control-review-20261027-premium-v1/projects/Premium Review'
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop)) {
    & $taskSdk build (Join-Path $taskRoot 'src/Trex.Desktop/Trex.Desktop.csproj') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" "-p:TrexReviewProfile=$taskHome" '-p:CreateHardLinksForCopyFilesToOutputDirectoryIfPossible=true' '-p:CreateHardLinksForCopyLocalIfPossible=true' '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex premium Home review build failed.' }
}
New-Item -ItemType Directory -Path $taskHome,$taskProject -Force | Out-Null
$taskSettings = Join-Path $taskHome 'settings.json'
if (-not (Test-Path -LiteralPath $taskSettings)) {
    # New isolated settings only. No credentials, remote endpoint or model task is created.
    [ordered]@{ schema_version=8; first_run_complete=$true; check_for_updates=$false; enabled_agents=@('codex','claude-code');
        workspace_panel_open=$true; workspace_panel_width=420; workspace_utility='Activity';
        notifications=@{enabled=$false}; theme='system' } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $taskSettings -Encoding utf8
    [ordered]@{ project=$taskProject; clean_exit=$true; last_page='home'; history_open=$false } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskHome 'state.json') -Encoding utf8
    'Isolated premium Home review. No task ran during preparation. Activity shows enabled identities even while idle; hover or keyboard-focus an orb for details. Usage retains the separate contribution ledger.' | Set-Content -LiteralPath (Join-Path $taskProject 'README.md') -Encoding utf8
}
$taskSaved = @{}
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME','DOTNET_ROOT')) { $taskSaved[$taskName] = [Environment]::GetEnvironmentVariable($taskName,'Process') }
try {
    $env:TREX_HOME=$taskHome; $env:TIREX_HOME=$taskHome; $env:TREX_HOME=$taskHome; $env:DOTNET_ROOT=Split-Path $taskSdk -Parent
    Write-Host "Executable: $taskDesktop"
    Write-Host "Isolated profile: $taskHome"
    if ($Launch) {
        $taskStart = @{FilePath=$taskDesktop; WorkingDirectory=$taskRoot; WindowStyle='Normal'; PassThru=$true}
        if ($SoftwareRendering) { $taskStart.ArgumentList=@('--software-rendering') }
        Start-Process @taskStart | Select-Object Id,Path
    } else { Write-Host 'Prepared only. Add -Launch to open Activity and inspect the redesigned Home.' }
}
finally { foreach ($taskName in $taskSaved.Keys) { [Environment]::SetEnvironmentVariable($taskName,$taskSaved[$taskName],'Process') } }
