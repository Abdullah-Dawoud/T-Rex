# Puts everything Spino needs into a published Windows app folder, so the person installs one thing and nothing else:
#
#   spino\python\   Python (python.org's embeddable build) with spino-tools and its packages in it
#   spino\models\   the offline wake word model (Vosk small English)
#
#   powershell tools/add-spino.ps1 -App <published app folder>
#
# Every download is pinned: Python and the model by SHA-256 here, the packages by hash in spino-requirements.txt.
# Needs a 64-bit Python 3.12 on PATH to install the packages. The parts are x64; on Windows on ARM they run through its x64 emulation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$App,
    # A folder that keeps the downloads between builds on one computer. A file from it is checked like a fresh download.
    [string]$Cache
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$App = (Resolve-Path -LiteralPath $App).Path

$pythonUrl = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip'
$pythonHash = '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3'
$modelUrl = 'https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip'
$modelHash = '30f26242c4eb449f948e42cb302dd7a686cb29a3423a8367f99ff41780942498'

$found = (& python -c "import sys, struct; print('%d.%d.%d' % (sys.version_info[0], sys.version_info[1], struct.calcsize('P') * 8))")
if ($LASTEXITCODE -or "$found".Trim() -ne '3.12.64') { throw "add-spino.ps1 needs 64-bit Python 3.12 on PATH (found: $found)." }

# Through .NET, not Get-FileHash or Expand-Archive: those are not always there when Windows PowerShell starts from PowerShell 7.
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Save-Verified([string]$Url, [string]$Hash, [string]$Path) {
    $kept = if ($Cache) { Join-Path $Cache (Split-Path $Url -Leaf) }
    if ($kept -and (Test-Path -LiteralPath $kept -PathType Leaf)) { Copy-Item -LiteralPath $kept -Destination $Path }
    for ($attempt = 1; -not (Test-Path -LiteralPath $Path); $attempt++) {
        try { Invoke-WebRequest $Url -OutFile $Path -UseBasicParsing }
        catch { Remove-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue; if ($attempt -ge 4) { throw "Download failed: $Url ($($_.Exception.Message))" }; Start-Sleep -Seconds (5 * $attempt) }
    }
    $stream = [IO.File]::OpenRead($Path)
    try { $actual = ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
    finally { $stream.Dispose() }
    if ($actual -ne $Hash) { throw "$Url does not have the expected SHA-256 (got $actual)." }
    if ($kept -and -not (Test-Path -LiteralPath $kept)) { New-Item -ItemType Directory -Path $Cache -Force | Out-Null; Copy-Item -LiteralPath $Path -Destination $kept }
}

# Runs a program and stops when it fails. What it writes to stderr is only a message: Windows PowerShell would stop on it when output is redirected.
function Invoke-Program([string]$Failure, [scriptblock]$Command) {
    $ErrorActionPreference = 'Continue'
    & $Command
    if ($LASTEXITCODE) { throw $Failure }
}

$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('add-spino-' + [Guid]::NewGuid().ToString('N')))).FullName
try {
    $python = Join-Path $App 'spino\python'
    $models = Join-Path $App 'spino\models'
    foreach ($folder in $python, $models) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }

    $zip = Join-Path $work 'python.zip'
    Save-Verified $pythonUrl $pythonHash $zip
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $python)
    # The embeddable build ignores site-packages until it is told about it.
    $pth = Join-Path $python 'python312._pth'
    if (-not (Test-Path -LiteralPath $pth)) { throw 'python312._pth is missing from the embeddable Python.' }
    [IO.File]::WriteAllText($pth, "python312.zip`r`n.`r`nLib\site-packages`r`nimport site`r`n", [Text.Encoding]::ASCII)

    $site = Join-Path $python 'Lib\site-packages'
    # srt (used by vosk) is published as source only; it is plain Python.
    Invoke-Program 'Installing the packages of spino-tools failed.' {
        & python -m pip install --disable-pip-version-check --no-warn-script-location --quiet --no-deps --require-hashes `
            --only-binary=:all: --no-binary=srt --target $site -r (Join-Path $PSScriptRoot 'spino-requirements.txt')
    }
    # From a copy without an earlier build's output, which pip would otherwise put in the package too.
    $source = (New-Item -ItemType Directory -Path (Join-Path $work 'spino-tools')).FullName
    Get-ChildItem -LiteralPath (Join-Path $root 'spino-tools') -Force | Where-Object { $_.Name -notin 'build', 'dist', '.pytest_cache' -and $_.Name -notlike '*.egg-info' } |
        Copy-Item -Destination $source -Recurse
    Invoke-Program 'Installing spino-tools failed.' {
        & python -m pip install --disable-pip-version-check --no-warn-script-location --quiet --no-deps --target $site $source
    }
    # Launchers with the build computer's path in them, and files only developers use.
    foreach ($extra in 'bin', 'pythonwin', 'PyWin32.chm') {
        $path = Join-Path $site $extra
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }

    $modelZip = Join-Path $work 'model.zip'
    Save-Verified $modelUrl $modelHash $modelZip
    [IO.Compression.ZipFile]::ExtractToDirectory($modelZip, $models)
    Copy-Item (Join-Path $root 'spino-tools/NOTICE.md') (Join-Path $App 'spino\NOTICE.md')

    # The bundled Python loads everything, finds the model, and answers over MCP the way T-Rex starts it.
    $bundled = Join-Path $python 'python.exe'
    Invoke-Program 'The bundled Python cannot load spino-tools.' {
        & $bundled -c "import spino_tools.server, vosk, sounddevice, uiautomation, pypdf, resvg_py, PIL.ImageGrab, winrt.windows.media.ocr; from spino_tools import wake; p = wake.model_path(); assert p.is_dir() and 'spino' in str(p), p; print('spino-tools ready, wake word model', p.name)"
    }
    Invoke-Program 'The MCP round trip with the bundled Python failed.' { & $bundled (Join-Path $PSScriptRoot 'spino-smoke.py') $bundled }
    # Compiled files of this check are made again on the person's computer; they only make the download larger.
    Get-ChildItem -LiteralPath $python -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force
}
finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
