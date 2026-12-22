<#
.SYNOPSIS
  Installs Spino's tools on this computer and, if you want, adds them to Claude Desktop, Cursor and Codex.

.EXAMPLE
  .\spino-tools\install.ps1
  .\spino-tools\install.ps1 -Register claude,cursor,codex

.NOTES
  The tools go into their own Python environment in %LOCALAPPDATA%\Trex\spino-tools\venv.
  Your contacts, tasks and routines stay in %APPDATA%\Trex\Spino; nothing personal is written to the repository.
#>
[CmdletBinding()]
param(
    [string[]] $Register = @(),
    [switch] $DryRun,
    # Also install the wake word "Spino" (works offline; downloads a 40 MB speech model once).
    [switch] $WakeWord
)

$ErrorActionPreference = 'Stop'
$source = $PSScriptRoot
$venv = Join-Path $env:LOCALAPPDATA 'Trex\spino-tools\venv'

# Windows PowerShell 5.1 turns any line a program writes to its error stream into a stopping error while
# $ErrorActionPreference is Stop, even when that stream is redirected. Probes run with Continue so a missing
# Python version (which prints to stderr) is just "not this one".
function Invoke-Probe([string] $exe, [string[]] $arguments) {
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $exe @arguments 2>$null | ForEach-Object { "$_" })
        if ($LASTEXITCODE -ne 0) { return @() }
        return $lines
    }
    catch { return @() }
}

# The Microsoft Store's Python keeps its own private copy of AppData: an environment created in %LOCALAPPDATA%
# ends up somewhere else, and files it writes to %APPDATA% (contacts, app settings) aren't the ones other programs
# read. So Spino uses a Python from python.org (or any other normal install) and never the Store one.
function Test-StorePython([string] $path) { return $path -match '\\WindowsApps\\|PythonSoftwareFoundation\.Python' }

function Find-Python {
    $candidates = New-Object System.Collections.Generic.List[object]
    if (Get-Command py -ErrorAction SilentlyContinue) {
        foreach ($version in '-3.13', '-3.12', '-3.11', '-3') { $candidates.Add(@('py', @($version))) }
    }
    foreach ($root in @((Join-Path $env:LOCALAPPDATA 'Programs\Python'), $env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if (-not $root -or -not (Test-Path $root)) { continue }
        Get-ChildItem $root -Directory -Filter 'Python3*' -ErrorAction SilentlyContinue | Sort-Object Name -Descending |
            ForEach-Object { $exe = Join-Path $_.FullName 'python.exe'; if (Test-Path $exe) { $candidates.Add(@($exe, @())) } }
    }
    foreach ($name in 'python', 'python3') {
        Get-Command $name -All -ErrorAction SilentlyContinue | ForEach-Object { $candidates.Add(@($_.Source, @())) }
    }
    $sawStore = $false
    foreach ($candidate in $candidates) {
        $probe = @($candidate[1]) + @('-c', 'import sys; print(sys.version_info >= (3, 11)); print(sys.executable); print(sys.base_prefix)')
        $answer = Invoke-Probe $candidate[0] $probe
        if ($answer.Count -lt 3) { continue }
        if (Test-StorePython ($answer[1] + ' ' + $answer[2])) { $sawStore = $true; continue }
        if ($answer[0].Trim() -eq 'True' -and (Test-Path $answer[1].Trim())) { return $answer[1].Trim() }
    }
    if ($sawStore) {
        throw ("The Python on this PC is the Microsoft Store one, and Spino can't use it (it keeps its files in a private folder). " +
            'Install Python from python.org with:  winget install Python.Python.3.12   then open a new terminal and run this again.')
    }
    throw 'Spino needs Python 3.11 or newer. Install it with:  winget install Python.Python.3.12   then open a new terminal and run this again.'
}

# Installing takes many seconds (finding Python, pip rebuilding the package), so after the first time it runs only when this folder
# changed since the last install: starting T-Rex stays quick.
$venvPython = Join-Path $venv 'Scripts\python.exe'
$stamp = Join-Path (Split-Path $venv) 'installed-from.txt'
$files = @(Get-ChildItem -LiteralPath $source -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(build|__pycache__|[^\\]*\.egg-info|tests)\\' })
$newest = ($files | Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
$fingerprint = "$($files.Count)|$(if ($newest) { $newest.Ticks })|wake=$([bool]$WakeWord)|$venvPython"
$current = if (Test-Path $stamp) { (Get-Content -LiteralPath $stamp -Raw -ErrorAction SilentlyContinue).Trim() } else { '' }
if ($current -eq $fingerprint -and (Test-Path $venvPython) -and $Register.Count -eq 0) {
    Write-Host 'spino-tools is up to date.'
    return
}

$python = Find-Python
Write-Host "Using Python: $python"

$venvPython = Join-Path $venv 'Scripts\python.exe'
# A copy made earlier from the Store's Python points at it; start that one again from scratch.
if ((Test-Path $venvPython) -and (Test-StorePython ((Invoke-Probe $venvPython @('-c', 'import sys; print(sys.base_prefix)')) -join ' '))) {
    Write-Host 'Replacing the Spino environment made with the Store Python.'
    Remove-Item -LiteralPath $venv -Recurse -Force
}
if (-not (Test-Path $venvPython)) {
    Write-Host "Creating $venv"
    & $python -m venv $venv
    if ($LASTEXITCODE -or -not (Test-Path $venvPython)) { throw "Could not create the Python environment in $venv." }
}

if ($current -ne $fingerprint -or -not (Test-Path $venvPython)) {
    & $venvPython -m pip install --quiet --disable-pip-version-check --upgrade pip
    $package = if ($WakeWord) { "$source[wake]" } else { $source }
    & $venvPython -m pip install --quiet --disable-pip-version-check --upgrade --force-reinstall --no-deps $package
    if ($LASTEXITCODE) { throw 'Could not install spino-tools.' }
    # Its dependencies too (only downloads what's missing).
    & $venvPython -m pip install --quiet --disable-pip-version-check $package
    if ($LASTEXITCODE) { throw 'Could not install spino-tools.' }
    Set-Content -LiteralPath $stamp -Value $fingerprint -Encoding UTF8
    Write-Host 'spino-tools is installed.'
}

if ($WakeWord -and -not $DryRun) {
    & $venvPython -m spino_tools.wake --download
    if ($LASTEXITCODE) { throw 'Could not download the wake word model.' }
    Write-Host 'The wake word is ready. Turn it on in T-Rex: Spino page > Wake word.'
}

if ($Register.Count -gt 0) {
    $clients = ($Register -join ',')
    $arguments = @('-m', 'spino_tools.register', '--clients', $clients)
    if ($DryRun) { $arguments += '--dry-run' }
    & $venvPython @arguments
    if ($LASTEXITCODE) { throw 'Registering the apps failed.' }
}

Write-Host ''
Write-Host 'To add Spino to any other app that speaks MCP, use:'
Write-Host "  command: $venvPython"
Write-Host '  args:    -m spino_tools'
