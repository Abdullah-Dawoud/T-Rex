<#
.SYNOPSIS
  Starts T-Rex from this folder: T-Rex with Spino, the floating voice and command assistant.

.DESCRIPTION
  The first time, it installs Spino's tools (in their own Python environment) and builds T-Rex. After that it just starts.
  Pass -Register claude,cursor,codex to also let those apps use Spino's tools.

.EXAMPLE
  .\start-trex.ps1
  .\start-trex.ps1 -Register claude,cursor,codex
  .\start-trex.ps1 -Check
#>
[CmdletBinding()]
param(
    [string[]] $Register = @(),
    # Also set up the wake word "Spino".
    [switch] $WakeWord,
    # Check everything Spino needs to control this computer, print what's wrong, and save the report (nothing on screen is touched).
    [switch] $Check
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# T-Rex needs the .NET 10 SDK to build from source. The dotnet that PATH finds first can be the wrong one
# (an x86 copy in "Program Files (x86)", or none in a terminal opened before the install), so look in every usual place.
function Get-DotnetSdks([string] $exe) {
    $ErrorActionPreference = 'Continue'
    try { return @(& $exe --list-sdks 2>$null | ForEach-Object { "$_" }) } catch { return @() }
}
$candidates = @()
if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }
if ($env:ProgramW6432) { $candidates += (Join-Path $env:ProgramW6432 'dotnet\dotnet.exe') }  # 64-bit, even from a 32-bit PowerShell
$candidates += (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')
$candidates += @(Get-Command dotnet -All -ErrorAction SilentlyContinue | ForEach-Object { $_.Source })
$candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
$candidates += (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')
$dotnet = $null
$seen = @()
foreach ($candidate in ($candidates | Where-Object { $_ } | Select-Object -Unique)) {
    if (-not (Test-Path $candidate)) { continue }
    $sdks = Get-DotnetSdks $candidate
    $seen += "  $candidate -> " + $(if ($sdks.Count) { ($sdks -join '; ') } else { 'no SDKs' })
    if ($sdks | Where-Object { $_ -match '^\s*10\.' }) { $dotnet = $candidate; break }
}
if (-not $dotnet) {
    Write-Host 'T-Rex needs the .NET 10 SDK, and none of the dotnet copies on this PC has it.' -ForegroundColor Yellow
    if ($seen.Count) { Write-Host 'What I found:'; $seen | ForEach-Object { Write-Host $_ } } else { Write-Host 'No dotnet was found at all.' }
    Write-Host 'Install it with:  winget install Microsoft.DotNet.SDK.10'
    Write-Host 'then open a new terminal and run .\start-trex.ps1 again.'
    exit 1
}
Write-Host "Using $dotnet" -ForegroundColor DarkGray
# Everything started from here (the build, its tools) uses the same copy.
$env:DOTNET_ROOT = Split-Path $dotnet
$env:PATH = (Split-Path $dotnet) + ";" + $env:PATH

# Spino's tools: the installer is quick when nothing changed, so it runs every time and keeps them in step with
# this folder after a git pull. The wake word parts stay installed once they were.
$spinoPython = Join-Path $env:LOCALAPPDATA 'Trex\spino-tools\venv\Scripts\python.exe'
$withWakeWord = [bool] $WakeWord
if (-not $withWakeWord -and (Test-Path $spinoPython)) {
    # Windows PowerShell 5.1 stops on a program's error output while ErrorActionPreference is Stop, even redirected.
    $ErrorActionPreference = 'Continue'
    try { & $spinoPython -c "import vosk" 2>$null; $withWakeWord = ($LASTEXITCODE -eq 0) } catch { }
    finally { $ErrorActionPreference = 'Stop' }
}
& (Join-Path $PSScriptRoot 'spino-tools\install.ps1') -Register $Register -WakeWord:$withWakeWord

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'

# T-Rex is built only when its code changed since the last build (a git pull, an edit): otherwise it starts straight away.
function Get-Fingerprint([string] $folder) {
    $files = @(Get-ChildItem -LiteralPath $folder -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
    $newest = ($files | Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
    return "$($files.Count)|$(if ($newest) { $newest.Ticks })"
}
$app = Join-Path $PSScriptRoot 'src\Trex.Desktop\bin\Release\net10.0\T-Rex.exe'
$stamp = Join-Path $PSScriptRoot 'src\Trex.Desktop\bin\Release\built-from.txt'

# Builds a project quietly: its warnings stay hidden, and everything it printed is shown only when it fails.
function Invoke-QuietBuild([string] $project) {
    $ErrorActionPreference = 'Continue'
    $output = @(& $dotnet build $project -c Release --nologo -v q -clp:NoSummary 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($code) {
        $output | Where-Object { $_ -match 'error' } | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        Write-Host "The build of $(Split-Path $project -Leaf) failed (see the lines above)." -ForegroundColor Red
        exit $code
    }
}

# A T-Rex started from this folder holds its files, so it can't be updated while it runs: it is closed first (its window gets the
# usual close, and only one that doesn't close in a few seconds is ended).
function Stop-ThisTRex {
    $folder = (Split-Path $app) + '\'
    $running = @(Get-Process -Name 'T-Rex' -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and $_.Path.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
    if (-not $running.Count) { return }
    Write-Host 'Closing T-Rex so it can be updated...' -ForegroundColor DarkGray
    foreach ($process in $running) { try { [void] $process.CloseMainWindow() } catch { } }
    foreach ($process in $running) {
        try { if (-not $process.WaitForExit(6000)) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue } } catch { }
    }
    Start-Sleep -Milliseconds 300
}

$fingerprint = Get-Fingerprint (Join-Path $PSScriptRoot 'src')
$built = if (Test-Path $stamp) { (Get-Content -LiteralPath $stamp -Raw -ErrorAction SilentlyContinue).Trim() } else { '' }
if ($built -ne $fingerprint -or -not (Test-Path $app)) {
    Stop-ThisTRex
    Write-Host 'Building T-Rex (only after an update)...' -ForegroundColor DarkGray
    Invoke-QuietBuild (Join-Path $PSScriptRoot 'src\Trex.Desktop')
    Set-Content -LiteralPath $stamp -Value $fingerprint -Encoding UTF8
}

if ($Check) {
    Write-Host 'Checking what Spino needs to control this computer...' -ForegroundColor Cyan
    # Which code this is (so an old copy shows at once), from wherever this folder is.
    $ErrorActionPreference = 'Continue'
    try {
        $commit = (& git -C $PSScriptRoot log -1 --format='%h %ci %s' 2>$null)
        $state = (& git -C $PSScriptRoot status -sb 2>$null | Select-Object -First 1)
        if ($commit) { Write-Host "Code: $commit ($state)" }
    } catch { }
    finally { $ErrorActionPreference = 'Stop' }
    Write-Host "Folder: $PSScriptRoot"
    $cli = Join-Path $PSScriptRoot 'src\Trex.Cli\bin\Release\net10.0\trex.exe'
    $cliStamp = Join-Path $PSScriptRoot 'src\Trex.Cli\bin\Release\built-from.txt'
    $cliBuilt = if (Test-Path $cliStamp) { (Get-Content -LiteralPath $cliStamp -Raw -ErrorAction SilentlyContinue).Trim() } else { '' }
    if ($cliBuilt -ne $fingerprint -or -not (Test-Path $cli)) {
        Invoke-QuietBuild (Join-Path $PSScriptRoot 'src\Trex.Cli')
        Set-Content -LiteralPath $cliStamp -Value $fingerprint -Encoding UTF8
    }
    & $cli spino-check --relay $app
    exit $LASTEXITCODE
}

Write-Host 'Starting T-Rex (with Spino). Press Ctrl+Alt+Space anywhere to talk to Spino.' -ForegroundColor Cyan
& $app
exit $LASTEXITCODE
