param([ValidateSet('Collaboration','Reliability','Panels','MediaTiming','ArtifactRepair','Universal','Production','Effortless','SetupRepair','Educational','MediaReliability','DispatchQuestions','Arabic','Recovery','ProductUX','Intelligent')][string]$ReviewName = 'Collaboration')
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TrexReviewTarget.ps1')
$taskPassed = 0
$taskReviewStem = if ($ReviewName -eq 'Panels') { 'trex-panels' } elseif ($ReviewName -eq 'Reliability') { 'trex-reliability' } else { 'trex-collaboration' }
$taskBuildStem = if ($ReviewName -eq 'Panels') { 'trex-panels-build' } elseif ($ReviewName -eq 'Reliability') { 'trex-reliability-build' } else { 'trex-ownership-build' }
if ($ReviewName -eq 'MediaTiming') { $taskReviewStem = 'trex-media-timing'; $taskBuildStem = 'trex-media-timing-build' }
if ($ReviewName -eq 'ArtifactRepair') { $taskReviewStem = 'trex-artifact-repair'; $taskBuildStem = 'trex-artifact-repair-build' }
if ($ReviewName -eq 'Universal') { $taskReviewStem = 'trex-universal'; $taskBuildStem = 'trex-universal-build' }
if ($ReviewName -eq 'Production') { $taskReviewStem = 'trex-production'; $taskBuildStem = 'trex-production-build' }
if ($ReviewName -eq 'Effortless') { $taskReviewStem = 'trex-effortless'; $taskBuildStem = 'trex-effortless-build' }
if ($ReviewName -eq 'SetupRepair') { $taskReviewStem = 'trex-effortless-repair'; $taskBuildStem = 'trex-effortless-repair-build' }
if ($ReviewName -eq 'Educational') { $taskReviewStem = 'trex-educational'; $taskBuildStem = 'trex-educational-build' }
if ($ReviewName -eq 'MediaReliability') { $taskReviewStem = 'trex-media-reliability'; $taskBuildStem = 'trex-media-reliability-build' }
if ($ReviewName -eq 'DispatchQuestions') { $taskReviewStem = 'trex-dispatch-questions'; $taskBuildStem = 'trex-dispatch-questions-build' }
if ($ReviewName -eq 'Arabic') { $taskReviewStem = 'trex-arabic'; $taskBuildStem = 'trex-arabic-build' }
if ($ReviewName -eq 'Recovery') { $taskReviewStem = 'trex-recovery'; $taskBuildStem = 'trex-recovery-build' }
if ($ReviewName -eq 'ProductUX') { $taskReviewStem = 'trex-product-ux'; $taskBuildStem = 'trex-reliability-build' }
if ($ReviewName -eq 'Intelligent') { $taskReviewStem = 'trex-intelligent'; $taskBuildStem = 'trex-panels-build' }
$taskLauncher = 'launch-' + $taskReviewStem + '-review.ps1'
function Assert-ReviewCheck([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:taskPassed++
}
function Assert-ReviewBlocked([scriptblock]$Action, [string]$Message) {
    try { & $Action | Out-Null } catch { $script:taskPassed++; return }
    throw $Message
}

# Real binary inspection is read-only. No app, desktop helper or provider is launched.
$taskReal = Resolve-TrexReviewTarget $taskRoot -ReviewName $ReviewName
Assert-ReviewCheck (-not $taskReal.native_automation_allowed) 'Native automation must remain blocked.'
Assert-ReviewCheck ([IO.Path]::GetFullPath((Get-TrexReviewEmbeddedProfile $taskReal.assembly)) -eq $taskReal.profile) 'Embedded profile is not isolated.'
$taskReader = ${function:Get-TrexReviewEmbeddedProfile}
$taskFixture = Join-Path $taskRoot ('.tmp/trex-launcher-tests/' + [guid]::NewGuid().ToString('N'))
$taskOutput = Join-Path $taskFixture ('.tmp/' + $taskBuildStem + '/Trex.Desktop/Debug/net10.0')
$taskProfile = Join-Path $taskFixture ('.tmp/' + $taskReviewStem + '-review/home')
if ($ReviewName -eq 'SetupRepair') { $taskProfile = Join-Path $taskFixture '.tmp/trex-effortless-review/repair-home' }
$taskManifest = Join-Path $taskFixture ('.tmp/' + $taskReviewStem + '-build-manifest.json')
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
New-Item -ItemType Directory -Path $taskProfile -Force | Out-Null
try {
    # Tiny fixture files and a stub metadata reader isolate target-resolution behavior.
    function Get-TrexReviewEmbeddedProfile { param([string]$Assembly); return $script:taskProfile }
    [IO.File]::WriteAllText((Join-Path $taskOutput 'T-Rex.exe'), 'fixture executable; never run')
    [IO.File]::WriteAllText((Join-Path $taskOutput 'T-Rex.dll'), 'fixture assembly; never load')
    $taskGood = Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName -AfterBuild
    Assert-ReviewCheck ($taskGood.executable -eq (Join-Path $taskOutput 'T-Rex.exe')) 'Target changed to an application alias.'
    $taskSavedManifest = Get-Content -LiteralPath $taskManifest -Raw
    $taskBad = $taskSavedManifest | ConvertFrom-Json
    $taskBad.profile = Join-Path $taskFixture 'installed-profile'
    $taskBad | ConvertTo-Json | Set-Content -LiteralPath $taskManifest
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Wrong manifest profile was accepted.'
    [IO.File]::WriteAllText($taskManifest, $taskSavedManifest)
    $taskBad = $taskSavedManifest | ConvertFrom-Json
    $taskBad.assembly = Join-Path $taskFixture 'installed/T-Rex.dll'
    $taskBad | ConvertTo-Json | Set-Content -LiteralPath $taskManifest
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Installed assembly alias was accepted.'
    [IO.File]::WriteAllText($taskManifest, $taskSavedManifest)
    $taskLink = Join-Path $taskFixture 'linked-output'
    New-Item -ItemType Junction -Path $taskLink -Target $taskOutput | Out-Null
    try { Assert-ReviewBlocked { Assert-TrexReviewPath (Join-Path $taskLink 'T-Rex.exe') $taskFixture } 'Linked output was accepted.' }
    finally { Remove-Item -LiteralPath $taskLink -Force }
    $taskProfileSaved = $taskProfile; $script:taskProfile = Join-Path $taskFixture 'installed-profile'
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Wrong embedded profile was accepted.'
    $script:taskProfile = $taskProfileSaved
    [IO.File]::AppendAllText((Join-Path $taskOutput 'T-Rex.exe'), ' changed')
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Changed executable was accepted.'
    [IO.File]::WriteAllText((Join-Path $taskOutput 'T-Rex.exe'), 'fixture executable; never run')
    [IO.File]::AppendAllText((Join-Path $taskOutput 'T-Rex.dll'), ' changed')
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Changed assembly was accepted.'
    [IO.File]::WriteAllText((Join-Path $taskOutput 'T-Rex.dll'), 'fixture assembly; never load')
    Remove-Item -LiteralPath (Join-Path $taskOutput 'T-Rex.exe')
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Missing executable fell back to installed T-Rex.'
    Assert-ReviewBlocked { Assert-TrexReviewPath (Join-Path $taskFixture '../outside.exe') $taskFixture } 'Escaping target path was accepted.'
    Remove-Item -LiteralPath $taskManifest
    [IO.File]::WriteAllText((Join-Path $taskOutput 'T-Rex.exe'), 'fixture executable; never run')
    Assert-ReviewBlocked { Resolve-TrexReviewTarget $taskFixture -ReviewName $ReviewName } 'Missing manifest was accepted.'
}
finally {
    ${function:Get-TrexReviewEmbeddedProfile} = $taskReader
    $taskResolvedFixture = [IO.Path]::GetFullPath($taskFixture)
    $taskExpectedPrefix = [IO.Path]::GetFullPath((Join-Path $taskRoot '.tmp/trex-launcher-tests')) + [IO.Path]::DirectorySeparatorChar
    if (-not $taskResolvedFixture.StartsWith($taskExpectedPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Refusing fixture cleanup outside test directory.' }
    Remove-Item -LiteralPath $taskResolvedFixture -Recurse -Force
}

$taskBefore = @{}
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME','DOTNET_ROOT')) { $taskBefore[$taskName] = [Environment]::GetEnvironmentVariable($taskName, 'Process') }
$taskValidation = & (Join-Path $PSScriptRoot $taskLauncher) -ValidateOnly
Assert-ReviewCheck ($null -ne $taskValidation -and $taskValidation.executable -eq $taskReal.executable) 'Launcher did not return a verified exact target.'
$taskStartInfo = New-TrexReviewStartInfo $taskValidation $taskRoot (Join-Path $env:USERPROFILE '.dotnet') -SoftwareRendering
Assert-ReviewCheck ($taskStartInfo.FileName -eq $taskReal.executable -and -not $taskStartInfo.UseShellExecute) 'Review launch can resolve through an application alias.'
Assert-ReviewCheck ($taskStartInfo.WindowStyle -eq [Diagnostics.ProcessWindowStyle]::Normal) 'Interactive review launch hides its window.'
foreach ($taskName in @('TREX_HOME','TIREX_HOME','TREX_HOME')) { Assert-ReviewCheck ($taskStartInfo.Environment[$taskName] -eq $taskReal.profile) 'Child profile does not override inherited configuration.' }
Assert-ReviewCheck ($taskStartInfo.ArgumentList.Contains('--software-rendering')) 'Software-rendering option was lost.'
Assert-ReviewBlocked { & (Join-Path $PSScriptRoot $taskLauncher) -ValidateOnly -Launch } 'Validation can launch an application.'
Assert-ReviewBlocked { & (Join-Path $PSScriptRoot $taskLauncher) -ValidateOnly -Build } 'Validation can mutate a build.'
foreach ($taskName in $taskBefore.Keys) { Assert-ReviewCheck ([Environment]::GetEnvironmentVariable($taskName, 'Process') -eq $taskBefore[$taskName]) 'Validation changed the parent environment.' }

# Exercise the real 5.1 runtime without changing the agent host's script execution policy.
# Parsing the launcher retains its file identity, so the bootstrap forwards the actual -File path.
$taskLegacy = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
if (Test-Path -LiteralPath $taskLegacy) {
    $taskLauncherLiteral = "'" + (Join-Path $PSScriptRoot $taskLauncher).Replace("'", "''") + "'"
    $taskLegacyHarness = @'
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5) { throw 'Expected the actual Windows PowerShell 5.1 host.' }
Set-Location ([IO.Path]::GetTempPath())
$taskTokens = $null; $taskErrors = $null
$taskAst = [Management.Automation.Language.Parser]::ParseFile(__LAUNCHER_LITERAL__, [ref]$taskTokens, [ref]$taskErrors)
if ($taskErrors.Count) { throw 'Launcher cannot be parsed by Windows PowerShell 5.1.' }
$taskResult = & $taskAst.GetScriptBlock() -ValidateOnly
if (-not $taskResult.executable) { throw 'Legacy handoff lost the verified target object.' }
$taskResult | ConvertTo-Json -Depth 5
'@
    $taskLegacyHarness = $taskLegacyHarness.Replace('__LAUNCHER_LITERAL__', $taskLauncherLiteral)
    $taskEncodedHarness = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($taskLegacyHarness))
    $taskLegacyOutput = & $taskLegacy -NoProfile -NonInteractive -EncodedCommand $taskEncodedHarness
    if ($LASTEXITCODE -ne 0) { throw 'Windows PowerShell 5.1 handoff failed.' }
    $taskLegacyResult = ($taskLegacyOutput -join [Environment]::NewLine) | ConvertFrom-Json
    Assert-ReviewCheck ($taskLegacyResult.executable -eq $taskReal.executable -and $taskLegacyResult.profile -eq $taskReal.profile) 'Legacy handoff changed the executable or profile.'
    Assert-ReviewCheck ($taskLegacyResult.native_automation_allowed -eq $false) 'Legacy handoff enabled native automation.'
}
Write-Output "Review target checks passed: $taskPassed. No Trex/T-Rex application or desktop helper was launched."





