param([switch]$Build, [switch]$Launch, [switch]$SoftwareRendering)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskSdk)) { $taskSdk = (Get-Command dotnet -ErrorAction Stop).Source }
$taskOutput = Join-Path $taskRoot '.tmp/trex-experience-review-v1-build'
$taskHome = Join-Path $taskRoot '.tmp/trex-control-review-20261027-experience-v1/home'
$taskProject = Join-Path $taskRoot '.tmp/trex-control-review-20261027-experience-v1/projects/coding'
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
$taskCli = Join-Path $taskOutput 'Trex.Cli/Debug/net10.0/trex.exe'
if ($Build -or -not (Test-Path -LiteralPath $taskDesktop) -or -not (Test-Path -LiteralPath $taskCli)) {
    & $taskSdk build (Join-Path $taskRoot 'Trex.slnx') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" "-p:TrexReviewProfile=$taskHome" '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex product experience review build failed.' }
}
$taskPrevious = @{}
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME','DOTNET_ROOT')) { $taskPrevious[$taskName] = [Environment]::GetEnvironmentVariable($taskName,'Process') }
try {
    $env:TREX_HOME = $taskHome; $env:TIREX_HOME = $taskHome; $env:TREX_HOME = $taskHome; $env:DOTNET_ROOT = Split-Path $taskSdk -Parent
    if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'experience-review-fixtures.json'))) {
        New-Item -ItemType Directory -Path $taskProject -Force | Out-Null
        & $taskCli memory experience-demo --project $taskProject
        if ($LASTEXITCODE -ne 0) { throw 'Could not prepare isolated synthetic product experience examples.' }
    }
    Write-Host "Executable: $taskDesktop"
    Write-Host "Isolated TREX_HOME: $taskHome"
    if ($Launch) {
        # Visible launch is explicit; fixtures never start an AI task or contact a provider account.
        $taskArguments = if ($SoftwareRendering) { @('--software-rendering') } else { @() }
        $taskLaunch = @{ FilePath=$taskDesktop; WorkingDirectory=$taskRoot; WindowStyle='Normal'; PassThru=$true }
        if ($taskArguments.Count) { $taskLaunch.ArgumentList=$taskArguments }
        Start-Process @taskLaunch | Select-Object Id,Path
        Write-Host 'Launch requested. A process ID does not establish native UI acceptance.'
    }
    else { Write-Host 'Prepared only. Add -Launch to open the isolated review application.' }
}
finally {
    foreach ($taskName in $taskPrevious.Keys) { [Environment]::SetEnvironmentVariable($taskName,$taskPrevious[$taskName],'Process') }
}
