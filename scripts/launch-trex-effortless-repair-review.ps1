param([switch]$Build, [switch]$Launch, [switch]$SoftwareRendering, [switch]$ValidateOnly)
$ErrorActionPreference = 'Stop'
if ($ValidateOnly -and ($Build -or $Launch)) { throw 'ValidateOnly cannot build or launch an application.' }
# Windows PowerShell 5.1 uses .NET Framework and cannot read the modern review metadata.
# Forward before importing the validator. Reuse an existing PowerShell 7 runtime only;
# CLIXML preserves the verified target object across the host boundary.
if ($PSVersionTable.PSVersion.Major -lt 7) {
    $taskPwshCandidates = @(
        (Join-Path $env:USERPROFILE '.cache/codex-runtimes/codex-primary-runtime/dependencies/native/powershell/pwsh.exe'),
        (Join-Path $env:ProgramFiles 'PowerShell/7/pwsh.exe')
    )
    $taskKnownPwsh = Get-Command pwsh -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($taskKnownPwsh) { $taskPwshCandidates += $taskKnownPwsh.Source }
    $taskPwsh = $taskPwshCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $taskPwsh) { throw 'This review validator requires an existing PowerShell 7 runtime. None was found; nothing was launched or installed.' }
    $taskForward = @()
    foreach ($taskSwitch in @('Build','Launch','SoftwareRendering','ValidateOnly')) {
        if ($PSBoundParameters[$taskSwitch]) { $taskForward += '-' + $taskSwitch }
    }
    & $taskPwsh -NoProfile -NonInteractive -OutputFormat XML -File $PSCommandPath @taskForward
    if ($LASTEXITCODE -ne 0) { throw "PowerShell 7 review validation failed (exit $LASTEXITCODE). No fallback application launch is permitted." }
    return
}
. (Join-Path $PSScriptRoot 'TrexReviewTarget.ps1')
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSdk = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
# Reuse existing native dependencies because disk space is limited. This is a local review output, never an installed copy.
$taskOutput = Join-Path $taskRoot '.tmp/trex-effortless-repair-build'
$taskHome = Join-Path $taskRoot '.tmp/trex-effortless-review/repair-home'
$taskDesktop = Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.exe'
# Check boundaries before any optional build or profile write as well as before launch.
foreach ($taskPath in @($taskOutput, $taskHome, $taskDesktop, (Join-Path $taskRoot '.tmp/trex-effortless-repair-build-manifest.json'))) {
    Assert-TrexReviewPath $taskPath $taskRoot | Out-Null
}
$taskBuilt = $false
if (-not $ValidateOnly -and ($Build -or -not (Test-Path -LiteralPath $taskDesktop))) {
    & (Join-Path $PSScriptRoot 'Test-TrexDiskSpace.ps1') -Path $taskOutput
    Assert-TrexReviewOutputIdle $taskOutput
    # A running review is preserved. Do not rebuild over an image or assembly in use.
    foreach ($taskBinary in @($taskDesktop, (Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/T-Rex.dll'), (Join-Path $taskOutput 'Trex.Desktop/Debug/net10.0/Trex.Core.dll'))) {
        if (Test-Path -LiteralPath $taskBinary) {
            try { $taskProbe = [IO.File]::Open($taskBinary, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None); $taskProbe.Dispose() }
            catch { throw 'Review binaries are in use or cannot be verified idle. Existing T-Rex processes were not modified. Build only after the review is closed by its owner.' }
        }
    }
    if (-not (Test-Path -LiteralPath $taskSdk)) { throw 'The existing review SDK is missing. No alternate runtime will be installed or selected.' }
    # The requested new isolated review uses one additional output; existing retained slots remain untouched.
    & $taskSdk build (Join-Path $taskRoot 'src/Trex.Desktop/Trex.Desktop.csproj') --no-restore --nologo "-p:TirexReviewArtifacts=$taskOutput" "-p:TrexReviewProfile=$taskHome" '-p:TrexAllowAdditionalReviewOutput=true' '-p:UsedAvaloniaProducts=' -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'T-Rex media setup repair build failed.' }
    $taskBuilt = $true
}
$taskTarget = Resolve-TrexReviewTarget $taskRoot -AfterBuild:$taskBuilt -ReviewName SetupRepair
if ($ValidateOnly) { return $taskTarget }
New-Item -ItemType Directory -Path $taskHome -Force | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'settings.json'))) {
    [ordered]@{schema_version=8;first_run_complete=$true;check_for_updates=$false;enabled_agents=@();workspace_panel_open=$true;workspace_panel_width=420;workspace_utility='Media';notifications=@{enabled=$false};theme='system'} |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $taskHome 'settings.json') -Encoding utf8
}
$taskFixture = Join-Path $taskRoot '.tmp/trex-effortless-visuals/production-session.json'
if (-not (Test-Path -LiteralPath (Join-Path $taskHome 'state.json')) -and (Test-Path -LiteralPath $taskFixture)) {
    Assert-TrexReviewPath $taskFixture $taskRoot | Out-Null
    $taskSeed = Get-Content -LiteralPath $taskFixture -Raw | ConvertFrom-Json
    $taskSeedId = [string]$taskSeed.id
    if ($taskSeedId -notmatch '^[A-Za-z0-9_-]{1,80}$') { throw 'Invalid local review fixture identity.' }
    $taskSessions = Join-Path $taskHome 'sessions'
    Assert-TrexReviewPath $taskSessions $taskRoot | Out-Null
    New-Item -ItemType Directory -Path $taskSessions -Force | Out-Null
    $taskSampleRoot = Assert-TrexReviewPath ([string]$taskSeed.project) (Join-Path $taskRoot '.tmp')
    $taskSeed.projectless = $false
    $taskSeed | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath (Join-Path $taskSessions ($taskSeedId + '.json')) -Encoding utf8
    $taskProjects = Join-Path $taskHome 'projects'
    Assert-TrexReviewPath $taskProjects $taskRoot | Out-Null
    New-Item -ItemType Directory -Path $taskProjects -Force | Out-Null
    $taskProjectKey = [IO.Path]::GetFullPath($taskSampleRoot).TrimEnd('/','\').ToLowerInvariant()
    $taskProjectHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($taskProjectKey))).Substring(0,16).ToLowerInvariant()
    [ordered]@{path=$taskSampleRoot;name='Original cartoon production';last_session_id='';allow_writes=$true} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskProjects ($taskProjectHash + '.json')) -Encoding utf8
    $taskVideoFixture = Join-Path $taskRoot '.tmp/trex-effortless-visuals/episode-session.json'
    if (Test-Path -LiteralPath $taskVideoFixture) {
        Assert-TrexReviewPath $taskVideoFixture $taskRoot | Out-Null
        $taskVideoSeed = Get-Content -LiteralPath $taskVideoFixture -Raw | ConvertFrom-Json
        $taskVideoId = [string]$taskVideoSeed.id
        if ($taskVideoId -notmatch '^[A-Za-z0-9_-]{1,80}$' -or $taskVideoId -eq $taskSeedId) { throw 'Invalid local video fixture identity.' }
        if ([IO.Path]::GetFullPath([string]$taskVideoSeed.project) -ne [IO.Path]::GetFullPath($taskSampleRoot)) { throw 'Episode fixture belongs to another review workspace.' }
        $taskVideoSeed.projectless = $false
        $taskVideoSeed | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath (Join-Path $taskSessions ($taskVideoId + '.json')) -Encoding utf8
    }
    [ordered]@{clean_exit=$true;project=$taskSampleRoot;last_page='home';history_open=$false} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskHome 'state.json') -Encoding utf8
}
if ($Launch) {
    # Never call sky.launch_app, an application alias, ShellExecute, or an installed-app recovery path.
    $taskStart = New-TrexReviewStartInfo $taskTarget $taskRoot (Split-Path $taskSdk -Parent) -SoftwareRendering:$SoftwareRendering
    $taskProcess = [Diagnostics.Process]::Start($taskStart)
    if ($null -eq $taskProcess) { throw 'The exact review executable did not start. No recovery launch is permitted.' }
    $taskActual = $taskProcess.MainModule.FileName
    if ([IO.Path]::GetFullPath($taskActual) -ne $taskTarget.executable) {
        throw 'Started process identity could not be verified. Native automation remains blocked; no process will be terminated.'
    }
    $taskTarget | Add-Member -NotePropertyName process_id -NotePropertyValue $taskProcess.Id
    $taskTarget | Add-Member -NotePropertyName observed_executable -NotePropertyValue $taskActual
}
$taskTarget




