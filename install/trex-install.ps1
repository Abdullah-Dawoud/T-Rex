# T-Rex installer for Windows (per user, no administrator rights).
#
# One-command install (PowerShell):
#   irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-Rex/main/install.ps1 | iex
#
# T-Rex-Setup.exe on the releases page runs this same script behind a small window.
#
# What it does:
#   1. Checks Windows 10/11 and the processor (x64 or ARM64).
#   2. Downloads the T-Rex package for this processor, SHA256SUMS.txt and its signature from GitHub Releases.
#   3. Verifies the signature of SHA256SUMS.txt with T-Rex's release key (ECDSA P-256, the key the app's updater uses),
#      then the package's SHA-256. Stops on any failure: a checksum file alone does not prove who published it.
#   4. Installs to %LOCALAPPDATA%\Programs\T-Rex, replacing only T-Rex's own files. The previous version is kept aside until the
#      new one answers "trex version" and, when it is started, reports that its window is ready. If any step fails, the previous
#      version is put back (and started again when the in-app updater closed it).
#   5. Adds the "trex" command to your user PATH, an "agex" command that forwards to it, and a "T-Rex" Start Menu shortcut. The first
#      install also adds a desktop shortcut, and T-Rex is listed in Windows' Installed apps, where it can be removed.
#   6. Starts T-Rex.
#   7. Retires an installation of the earlier product (AGEX) in %LOCALAPPDATA%\Programs\AGEX: its folder, its PATH entry and its
#      Start Menu shortcut. Only folders whose install.json was written by the AGEX or T-Rex installer are touched.
# It never installs, changes or removes Codex, Antigravity, other agents or your projects. Settings and history in
# %LOCALAPPDATA%\Trex are never touched (except with -Uninstall -Purge).
#
# Other uses:
#   -Uninstall [-Purge]                       remove T-Rex (and with -Purge also its settings and history)
#   -Package <zip> -ExpectedSha256 <hash>     install a package that was already downloaded and verified (the in-app updater)
#   -FromFolder <dir>                         move an existing AGEX-era installation (identified by its install.json) to the T-Rex folder
#   -ResultFile <json> -LogFile <log> -ReadyFile <json>
#                                             used by the in-app updater: where to record the outcome, a transcript of this run,
#                                             and the file the new T-Rex writes once its window is ready (the health check)
[CmdletBinding()]
param(
    [string]$Version = "latest",
    [string]$Repository = "Abdullah-Dawoud/T-rex",
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\T-Rex"),
    [string]$Package,
    [string]$Checksums,
    [string]$ExpectedSha256,
    [string]$FromFolder,
    [int]$WaitForExit = 0,
    [string]$ResultFile,
    [string]$LogFile,
    [string]$ReadyFile,
    [int]$ReadyTimeoutSeconds = 180,
    [string]$LegacyDir = (Join-Path $env:LOCALAPPDATA "Programs\AGEX"),
    [string]$PathVariable = "Path",
    [string]$ShortcutFolder = [Environment]::GetFolderPath("Programs"),
    [switch]$NoLaunch,
    [switch]$NoShortcut,
    [switch]$NoPath,
    [switch]$Uninstall,
    [switch]$Purge
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$script:Step = "start"
$script:StopMessage = $null
$script:TargetVersion = ""
$script:Transcript = $false

function Write-Step { param([string]$Text) Write-Host "  $Text" }
function Set-Step { param([string]$Name) $script:Step = $Name }
# Ends the install with a plain message. The install's catch block puts the previous version back and records the result.
function Stop-Install { param([string]$Text) $script:StopMessage = $Text; throw $Text }

if ($LogFile) {
    $LogFile = [IO.Path]::GetFullPath($LogFile)
    New-Item -ItemType Directory -Path (Split-Path -Parent $LogFile) -Force | Out-Null
    try { Start-Transcript -LiteralPath $LogFile -Append | Out-Null; $script:Transcript = $true } catch { Write-Host "  Could not start the log: $($_.Exception.Message)" }
}

# Records the outcome for the app, which shows it on its next start. Written to a temporary file first so a reader never sees half a record.
function Write-Result {
    param([bool]$Ok, [string]$Message, [string]$PreviousDir)
    if (-not $ResultFile) { return }
    try {
        $record = [ordered]@{
            ok = $Ok
            version = $script:TargetVersion
            failed_step = $(if ($Ok) { $null } else { $script:Step })
            message = $Message
            log_path = $(if ($LogFile) { $LogFile } else { $null })
            previous_dir = $(if ($PreviousDir) { $PreviousDir } else { $null })
            finished_at = (Get-Date).ToUniversalTime().ToString("o")
        }
        $full = [IO.Path]::GetFullPath($ResultFile)
        New-Item -ItemType Directory -Path (Split-Path -Parent $full) -Force | Out-Null
        [IO.File]::WriteAllText("$full.tmp", ($record | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath "$full.tmp" -Destination $full -Force
    }
    catch { Write-Host "  Could not write the update result: $($_.Exception.Message)" }
}

function Stop-Log { if ($script:Transcript) { try { Stop-Transcript | Out-Null } catch { } } }

function Exit-Failure {
    param([string]$Text)
    Write-Host "T-Rex: $Text" -ForegroundColor Red
    Write-Result $false $Text $null
    Stop-Log
    exit 1
}

$InstallDir = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\', '/')
$LegacyDir = [IO.Path]::GetFullPath($LegacyDir).TrimEnd('\', '/')
$parent = [IO.Directory]::GetParent($InstallDir)
if (-not $parent -or $InstallDir -eq $parent.Root.FullName.TrimEnd('\', '/')) { Exit-Failure "Choose an installation subdirectory." }
if ($PathVariable -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { Exit-Failure "Invalid PATH variable name." }
$marker = Join-Path $InstallDir "install.json"
$shortcutPath = Join-Path $ShortcutFolder "T-Rex.lnk"
$legacyShortcutPath = Join-Path $ShortcutFolder "AGEX.lnk"
$dataRoot = if ($env:TREX_HOME) { $env:TREX_HOME } elseif ($env:TIREX_HOME) { $env:TIREX_HOME } elseif ($env:AGEX_HOME) { $env:AGEX_HOME } else { Join-Path $env:LOCALAPPDATA "Trex" }
$dataRoot = [IO.Path]::GetFullPath($dataRoot).TrimEnd('\', '/')
$compare = [StringComparison]::OrdinalIgnoreCase
if (("$dataRoot\").StartsWith("$InstallDir\", $compare) -or ("$InstallDir\").StartsWith("$dataRoot\", $compare)) {
    Exit-Failure "Install and profile directories must be separate."
}

# T-Rex release key (ECDSA P-256, SubjectPublicKeyInfo). Same key as UpdateService.ReleasePublicKeyPem in the app.
$ReleasePublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE0HGwIt5P09Hj/A4lKB0lE22kcBnkYQCYv1eYcF65np+mOzlDTxbs/d1qT9VmsIoo5NJ7GfEpvMWW022/HxbkGw=="

# Verifies a DER (RFC 3279) ECDSA-SHA256 signature over $Data with the release key. Works in Windows PowerShell 5.1 and PowerShell 7.
function Test-ReleaseSignature([byte[]]$Data, [byte[]]$Signature) {
    try {
        $spki = [Convert]::FromBase64String($ReleasePublicKey)
        $point = $spki[($spki.Length - 65)..($spki.Length - 1)]
        if ($point[0] -ne 4) { return $false }
        # BCRYPT_ECCPUBLIC_BLOB: magic "ECS1" (P-256 public), key length 32, then X and Y.
        $blob = [byte[]](@(0x45, 0x43, 0x53, 0x31, 32, 0, 0, 0) + $point[1..64])
        $key = [Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
        $ecdsa = New-Object Security.Cryptography.ECDsaCng($key)
        $ecdsa.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
        # DER SEQUENCE { INTEGER r, INTEGER s } to the 64-byte r||s form CNG expects.
        if ($Signature.Length -lt 8 -or $Signature[0] -ne 0x30) { return $false }
        $index = 2; if ($Signature[1] -band 0x80) { $index = 2 + ($Signature[1] -band 0x7F) }
        $raw = New-Object byte[] 64
        foreach ($part in 0, 1) {
            if ($Signature[$index] -ne 0x02) { return $false }
            $length = $Signature[$index + 1]; $value = $Signature[($index + 2)..($index + 1 + $length)]
            $value = @($value | Select-Object -Skip ([Math]::Max(0, $length - 32)))
            if ($value.Count -gt 32) { return $false }
            [Array]::Copy([byte[]]$value, 0, $raw, $part * 32 + (32 - $value.Count), $value.Count)
            $index += 2 + $length
        }
        return $ecdsa.VerifyData($Data, $raw)
    }
    catch { return $false }
}

# SHA-256 and zip extraction through .NET, not Get-FileHash or Expand-Archive: Windows PowerShell started from PowerShell 7 inherits its
# module path, loads PowerShell 7's script modules and then has neither command.
function Get-Sha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { return ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($stream)) -replace '-', '') }
    finally { $stream.Dispose() }
}

# Downloads to a file. Invoke-WebRequest in Windows PowerShell 5.1 holds the whole response in memory and shows nothing until it ends,
# so a large package on a slow line looks frozen. curl.exe (in Windows 10 1803 and later) streams to disk, shows progress, retries and
# resumes; without it, .NET streams the file and the percentage is printed. Each way is tried a few times before the install stops.
function Save-Download([string]$Url, [string]$Path, [switch]$Progress) {
    $curl = Join-Path $env:SystemRoot "System32\curl.exe"
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        if (Test-Path -LiteralPath $curl -PathType Leaf) {
            $arguments = @('-fL', '--retry', '5', '--retry-delay', '3', '--connect-timeout', '30', '-C', '-', '-o', $Path, $Url)
            if ($Progress) { $arguments = @('--progress-bar') + $arguments } else { $arguments = @('-sS') + $arguments }
            & $curl @arguments
            if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
        }
        try {
            Add-Type -AssemblyName System.Net.Http
            $client = New-Object System.Net.Http.HttpClient
            $client.Timeout = [TimeSpan]::FromHours(2)
            $client.DefaultRequestHeaders.UserAgent.ParseAdd("T-Rex-Installer")
            $response = $client.GetAsync($Url, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            [void]$response.EnsureSuccessStatusCode()
            $total = $response.Content.Headers.ContentLength
            $body = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            $output = [IO.File]::Create($Path)
            try {
                $buffer = New-Object byte[] 1048576; $done = 0L; $shown = -10
                while (($read = $body.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    $output.Write($buffer, 0, $read); $done += $read
                    if ($Progress -and $total -gt 0) {
                        $percent = [int](100 * $done / $total)
                        if ($percent -ge $shown + 10) { $shown = $percent - ($percent % 10); Write-Host "  $percent%" }
                    }
                }
            }
            finally { $output.Dispose(); $body.Dispose(); $client.Dispose() }
            return
        }
        catch {
            if ($attempt -eq 4) { Stop-Install "Download failed: $Url ($($_.Exception.Message))." }
            Write-Step "Download interrupted, trying again ($attempt of 3)..."
            Start-Sleep -Seconds (5 * $attempt)
        }
    }
}

function Expand-Zip([string]$Zip, [string]$Destination) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # Refuses entries that would land outside the destination folder.
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $Destination)
}

function Assert-NoReparsePoint([string]$Path) {
    for ($itemPath = $Path; $itemPath; $itemPath = [IO.Path]::GetDirectoryName($itemPath)) {
        $item = Get-Item -LiteralPath $itemPath -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { Stop-Install "Reparse points are unsupported in install paths: $itemPath" }
    }
}

# True when the folder holds an install.json written by the T-Rex or AGEX installer.
function Test-OwnedFolder([string]$Folder) {
    $file = Join-Path $Folder "install.json"
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
    $item = Get-Item -LiteralPath $file -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
    try { return ((Get-Content -LiteralPath $file -Raw | ConvertFrom-Json).product -in @("T-Rex", "AGEX")) }
    catch { return $false }
}

function Test-OwnedInstall { Test-OwnedFolder $InstallDir }

# Removes a folder, retrying while a virus scanner or a process that just exited still holds a file. Returns $false instead of failing.
function Remove-Tree([string]$Path) {
    for ($attempt = 1; $attempt -le 6; $attempt++) {
        if (-not (Test-Path -LiteralPath $Path)) { return $true }
        try { Remove-Item -LiteralPath $Path -Recurse -Force; return $true }
        catch { if ($attempt -lt 6) { Start-Sleep -Milliseconds (500 * $attempt) } }
    }
    return -not (Test-Path -LiteralPath $Path)
}

# Every process whose program file is inside one of the folders (exact folder prefix), except this script.
function Get-ProcessesIn([string[]]$Folders) {
    $prefixes = @($Folders | Where-Object { $_ } | ForEach-Object { ([IO.Path]::GetFullPath($_)).TrimEnd('\') + '\' })
    @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
            $path = $null
            try { $path = $_.Path } catch { }
            $candidate = $path
            $_.Id -ne $PID -and $candidate -and @($prefixes | Where-Object { $candidate.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
        })
}

# Asks each process running from the folders to close, by exact path. A process that stays open stops the install with its name and id.
function Close-ProcessesIn([string[]]$Folders) {
    foreach ($process in (Get-ProcessesIn $Folders)) {
        Write-Step "Closing $($process.ProcessName) (process $($process.Id))..."
        # Spino's tools (the bundled Python) have no window to close and keep nothing unsaved.
        if (@($Folders | Where-Object { $_ -and (Test-InFolder $process.Path (Join-Path $_ 'spino')) }).Count) {
            try { $process.Kill() } catch { }
        }
        try { if ($process.MainWindowHandle -ne 0) { [void]$process.CloseMainWindow() } } catch { }
        if (-not $process.WaitForExit(10000)) {
            Stop-Install "$($process.ProcessName) (process $($process.Id)) is still running from $(Split-Path -Parent $process.Path). Close it, then run the update again."
        }
    }
}

# Adds and removes exact entries of the user's PATH. Only entries named here are removed; nothing else changes.
# The raw registry value is edited in place: it is read without expanding %VARIABLE% references and written back
# with its original kind (REG_EXPAND_SZ stays REG_EXPAND_SZ), so every other segment is kept byte for byte.
# [Environment]::GetEnvironmentVariable would expand those references and SetEnvironmentVariable would store the
# expanded text, so installing or uninstalling used to freeze the user's variable references.
# Writing the registry value directly does not broadcast WM_SETTINGCHANGE, so a short-lived marker variable is set
# and removed through [Environment]::SetEnvironmentVariable, which broadcasts it; new programs started from Explorer
# (and terminals opened from it) then see the change without signing out.
function Set-UserPath {
    param([string]$Add, [string[]]$Remove = @())
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Environment")
    try {
        $current = $key.GetValue($PathVariable, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $kind = [Microsoft.Win32.RegistryValueKind]::ExpandString
        if ($null -ne $current) {
            $existing = $key.GetValueKind($PathVariable)
            if ($existing -eq [Microsoft.Win32.RegistryValueKind]::String) { $kind = $existing }
        }
        $isEntry = {
            param($segment, $path)
            if (-not $segment -or -not $path) { return $false }
            $wanted = $path.TrimEnd('\')
            $segment.TrimEnd('\') -ieq $wanted -or [Environment]::ExpandEnvironmentVariables($segment).TrimEnd('\') -ieq $wanted
        }
        $segments = @(if ("$current") { "$current" -split ';' })
        $kept = @($segments | Where-Object { $segment = $_; -not ($Remove | Where-Object { & $isEntry $segment $_ }) })
        if ($Add -and -not ($kept | Where-Object { & $isEntry $_ $Add })) {
            if ($kept.Count -gt 0 -and $kept[-1] -eq '') { $kept[-1] = $Add } else { $kept += $Add }
        }
        $new = $kept -join ';'
        if ($new -ceq "$current") { return }
        if ($new) { $key.SetValue($PathVariable, $new, $kind) } elseif ($null -ne $current) { $key.DeleteValue($PathVariable, $false) }
    } finally { $key.Dispose() }
    $marker = "TREX_INSTALL_PATH_REFRESH"
    [Environment]::SetEnvironmentVariable($marker, "1", "User")
    [Environment]::SetEnvironmentVariable($marker, $null, "User")
}

function Get-ShortcutTarget([string]$Link) {
    try { return (New-Object -ComObject WScript.Shell).CreateShortcut($Link).TargetPath } catch { return $null }
}

function Test-InFolder([string]$Path, [string]$Folder) {
    $Path -and $Path.StartsWith($Folder.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

# The folder T-Rex installs to unless it is told another one. Only that install gets a desktop shortcut and an entry in Installed apps:
# a second copy (-InstallDir) never touches what belongs to the first.
$defaultInstall = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA "Programs\T-Rex")).TrimEnd('\', '/')
$isDefaultInstall = $InstallDir -ieq $defaultInstall
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\T-Rex"
$desktopShortcutPath = Join-Path ([Environment]::GetFolderPath("DesktopDirectory")) "T-Rex.lnk"

# Lists T-Rex in Windows' Installed apps, for this user, with an uninstall that keeps settings and history.
function Set-InstalledApp([string]$InstalledVersion) {
    $powershell = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
    $remove = '"{0}" -NoProfile -ExecutionPolicy Bypass -File "{1}" -Uninstall' -f $powershell, (Join-Path $InstallDir "install\trex-install.ps1")
    $size = [int]((Get-ChildItem -LiteralPath $InstallDir -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum / 1KB)
    New-Item -Path $uninstallKey -Force | Out-Null
    foreach ($value in @{ DisplayName = "T-Rex"; DisplayVersion = $InstalledVersion; Publisher = "T-Rex contributors"; DisplayIcon = (Join-Path $InstallDir "T-Rex.exe")
            InstallLocation = $InstallDir; UninstallString = $remove; URLInfoAbout = "https://github.com/$Repository" }.GetEnumerator()) {
        New-ItemProperty -Path $uninstallKey -Name $value.Key -Value $value.Value -PropertyType String -Force | Out-Null
    }
    foreach ($value in @{ EstimatedSize = $size; NoModify = 1; NoRepair = 1 }.GetEnumerator()) {
        New-ItemProperty -Path $uninstallKey -Name $value.Key -Value $value.Value -PropertyType DWord -Force | Out-Null
    }
}

# ------------------------------------------------------------------ uninstall
if ($Uninstall) {
    try {
        Write-Host "T-Rex uninstall" -ForegroundColor Cyan
        if (-not (Test-OwnedInstall)) { Stop-Install "No T-Rex installation found in $InstallDir." }
        Assert-NoReparsePoint $InstallDir
        if ($Purge) { Assert-NoReparsePoint $dataRoot }
        Set-Location $env:TEMP
        Close-ProcessesIn @($InstallDir)
        if (-not $NoPath) { Set-UserPath -Remove @($InstallDir, (Join-Path $InstallDir "bin")) }
        if (-not $NoShortcut) {
            foreach ($link in $legacyShortcutPath, $shortcutPath, $desktopShortcutPath) {
                if ((Test-Path -LiteralPath $link) -and (Test-InFolder (Get-ShortcutTarget $link) $InstallDir)) { Remove-Item -LiteralPath $link -Force; Write-Step "Removed the Start Menu shortcut $(Split-Path -Leaf $link)" }
            }
            $runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
            $desktopPath = Join-Path $InstallDir 'T-Rex.exe'
            $ownCommands = @($desktopPath, ('"{0}"' -f $desktopPath), ('"{0}" --minimized' -f $desktopPath))
            foreach ($name in 'T-Rex', 'Trex', 'AGEX') {
                $entry = Get-ItemProperty -LiteralPath $runKey -Name $name -ErrorAction SilentlyContinue
                if ($entry -and $entry.$name -in $ownCommands) {
                    Remove-ItemProperty -LiteralPath $runKey -Name $name
                    Write-Step "Removed start-with-Windows"
                }
            }
        }
        if (-not (Remove-Tree $InstallDir)) { Stop-Install "Could not remove $InstallDir. A file in it is still in use; close T-Rex and try again." }
        Write-Step "Removed $InstallDir"
        if ($isDefaultInstall -and (Test-Path -LiteralPath $uninstallKey)) { Remove-Item -LiteralPath $uninstallKey -Recurse -Force }
        if ($Purge) {
            if (Test-Path -LiteralPath $dataRoot) { Remove-Item -LiteralPath $dataRoot -Recurse -Force; Write-Step "Removed T-Rex settings and history ($dataRoot)" }
        }
        else { Write-Step "Your T-Rex settings and history were kept in $dataRoot (use -Purge to remove them)." }
        Write-Host "T-Rex was removed. Your agents and projects were not touched." -ForegroundColor Green
        Stop-Log
        exit 0
    }
    catch {
        $text = if ($script:StopMessage) { $script:StopMessage } else { $_.Exception.Message }
        Write-Host "T-Rex: $text" -ForegroundColor Red
        Stop-Log
        exit 1
    }
}

# -------------------------------------------------------------------- install
Write-Host "T-Rex installer" -ForegroundColor Cyan
if ($Package -and $Package -match '-(\d+\.\d+\.\d+)-') { $script:TargetVersion = $Matches[1] }
elseif ($Version -ne "latest") { $script:TargetVersion = $Version.TrimStart('v') }

$work = $null
$candidate = $null
$previous = $null
$movedAside = $false
$swapped = $false
$appClosed = $false
$exitCode = 0
$id = [Guid]::NewGuid().ToString('N')
try {
    Set-Step "check-system"
    if ([Environment]::OSVersion.Platform -ne "Win32NT") { Stop-Install "This installer is for Windows. On macOS or Linux use trex-install.sh." }
    $os = [Environment]::OSVersion.Version
    if ($os.Major -lt 10) { Stop-Install "Windows 10 or newer is required." }
    $arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64" -or $env:PROCESSOR_ARCHITEW6432 -eq "ARM64") { "arm64" } elseif ([Environment]::Is64BitOperatingSystem) { "x64" } else { "" }
    if (-not $arch) { Stop-Install "T-Rex needs 64-bit Windows (x64 or ARM64)." }
    Write-Step ("Windows {0}.{1}, {2}" -f $os.Major, $os.Build, $arch)
    Assert-NoReparsePoint $InstallDir

    Set-Step "close-app"
    if ($WaitForExit -gt 0) {
        $waiting = Get-Process -Id $WaitForExit -ErrorAction SilentlyContinue
        if ($waiting) {
            Write-Step "Waiting for T-Rex to close..."
            if (-not $waiting.WaitForExit(60000)) {
                try { if ($waiting.MainWindowHandle -ne 0) { [void]$waiting.CloseMainWindow() } } catch { }
                if (-not $waiting.WaitForExit(15000)) { Stop-Install "T-Rex (process $WaitForExit) did not close. Close it, then try the update again." }
            }
        }
        $appClosed = $true
    }

    $work = Join-Path $env:TEMP ("trex-install-" + $id)
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    $actual = $null
    if ($FromFolder) {
        Set-Step "verify"
        $FromFolder = [IO.Path]::GetFullPath($FromFolder).TrimEnd('\', '/')
        Assert-NoReparsePoint $FromFolder
        if ($FromFolder -ieq $InstallDir) { Stop-Install "The folder to move from is already the installation folder." }
        # Only an existing installation (its install.json written by the AGEX or T-Rex installer) is moved; never an arbitrary folder.
        if (-not (Test-OwnedFolder $FromFolder)) { Stop-Install "$FromFolder is not an AGEX or T-Rex installation, so it was not moved." }
        $source = "migrated:" + $FromFolder
    }
    else {
        Set-Step "download"
        if ($Package) {
            if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) { Stop-Install "Package not found: $Package" }
            $zip = (Resolve-Path -LiteralPath $Package).Path
            $source = "local:" + (Split-Path -Leaf $zip)
        }
        else {
            [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
            # "latest" includes pre-releases: /releases lists the newest first.
            $api = if ($Version -eq "latest") { "https://api.github.com/repos/$Repository/releases?per_page=10" } else { "https://api.github.com/repos/$Repository/releases/tags/v$($Version.TrimStart('v'))" }
            # Assign first: Windows PowerShell 5.1 emits a JSON array as one object, and piping the variable enumerates it.
            try { $releases = Invoke-RestMethod -Uri $api -Headers @{ "User-Agent" = "T-Rex-Installer" } -TimeoutSec 30; $info = $releases | Where-Object { -not $_.draft } | Select-Object -First 1 }
            catch { Stop-Install "Could not find a T-Rex release at github.com/$Repository ($($_.Exception.Message))." }
            if (-not $info) { Stop-Install "No T-Rex release has been published at github.com/$Repository yet." }
            $script:TargetVersion = $info.tag_name.TrimStart('v')
            $wanted = "trex-$($script:TargetVersion)-win-$arch.zip"
            # The release publishes the same package under the friendly download name too; either one installs.
            $friendly = "T-Rex-win-$arch.zip"
            $asset = @($info.assets | Where-Object { $_.name -eq $wanted })
            if (-not $asset.Count) { $asset = @($info.assets | Where-Object { $_.name -eq $friendly }) }
            if ($asset.Count -and $asset[0].name -ne $wanted) { $wanted = $asset[0].name }
            $sumAsset = @($info.assets | Where-Object { $_.name -eq "SHA256SUMS.txt" })
            $sigAsset = @($info.assets | Where-Object { $_.name -eq "SHA256SUMS.txt.sig" })
            if (-not $asset.Count) { Stop-Install "The release $($info.tag_name) has no package for Windows $arch (looked for trex-$($script:TargetVersion)-win-$arch.zip and $friendly)." }
            if (-not $sumAsset.Count) { Stop-Install "The release $($info.tag_name) has no checksum file, so it will not be installed." }
            if (-not $sigAsset.Count) { Stop-Install "The release $($info.tag_name) has no signed checksum file, so it will not be installed." }
            $zip = Join-Path $work $wanted
            $Checksums = Join-Path $work "SHA256SUMS.txt"
            $megabytes = [math]::Round($asset[0].size / 1MB)
            Write-Step "Downloading T-Rex $($info.tag_name) for $arch ($megabytes MB)..."
            Save-Download $asset[0].browser_download_url $zip -Progress
            Save-Download $sumAsset[0].browser_download_url $Checksums
            $signatureFile = "$Checksums.sig"
            Save-Download $sigAsset[0].browser_download_url $signatureFile
            Set-Step "verify"
            # Authenticity first: the checksum list must carry T-Rex's release signature.
            if (-not (Test-ReleaseSignature ([IO.File]::ReadAllBytes($Checksums)) ([IO.File]::ReadAllBytes($signatureFile)))) {
                Stop-Install "The release signature is not valid. The download may be altered; nothing was installed."
            }
            Write-Step "Release signature verified"
            $source = "github:$Repository@$($info.tag_name)"
        }

        # Verify before anything is extracted or run.
        Set-Step "verify"
        $name = Split-Path -Leaf $zip
        $expected = $ExpectedSha256
        if (-not $expected) {
            if (-not $Checksums) { $Checksums = Join-Path (Split-Path -Parent $zip) "SHA256SUMS.txt" }
            if (-not (Test-Path -LiteralPath $Checksums -PathType Leaf)) { Stop-Install "SHA256SUMS.txt not found, so the package cannot be verified." }
            # A local checksum list proves authenticity only with T-Rex's signature beside it.
            if ($Package) {
                $localSignature = "$Checksums.sig"
                if (-not (Test-Path -LiteralPath $localSignature -PathType Leaf) -or
                    -not (Test-ReleaseSignature ([IO.File]::ReadAllBytes($Checksums)) ([IO.File]::ReadAllBytes($localSignature)))) {
                    Stop-Install "SHA256SUMS.txt is not signed with the T-Rex release key. Pass -ExpectedSha256 with a hash you obtained from a trusted source, or use the signed release files."
                }
                Write-Step "Release signature verified"
            }
            $expected = @(Get-Content -LiteralPath $Checksums | Where-Object { $_ -match ('\s\*?' + [regex]::Escape($name) + '$') } | ForEach-Object { ($_ -split '\s+')[0] }) | Select-Object -First 1
            if (-not $expected) { Stop-Install "$name is not listed in SHA256SUMS.txt." }
        }
        $actual = Get-Sha256 $zip
        if ($actual -ne $expected.ToUpperInvariant()) { Stop-Install "Checksum mismatch for $name. The download may be damaged or altered; nothing was installed." }
        Write-Step "Checksum verified (SHA-256 $($actual.Substring(0, 16))...)"
    }

    Set-Step "extract"
    if (Test-Path -LiteralPath $InstallDir) {
        if (-not (Test-Path -LiteralPath $InstallDir -PathType Container) -or
            (-not (Test-OwnedInstall) -and @(Get-ChildItem -LiteralPath $InstallDir -Force).Count)) {
            Stop-Install "$InstallDir exists and is not an owned installation. Choose another directory."
        }
    }
    New-Item -ItemType Directory -Path $parent.FullName -Force | Out-Null
    $candidate = (New-Item -ItemType Directory -Path (Join-Path $parent.FullName ".trex-new-$id")).FullName
    $previous = Join-Path $parent.FullName ".trex-old-$id"
    if ($FromFolder) { Copy-Item -Path (Join-Path $FromFolder '*') -Destination $candidate -Recurse -Force }
    else { Expand-Zip $zip $candidate }
    foreach ($entry in 'trex.exe', 'T-Rex.exe', 'VERSION') {
        if (-not (Test-Path -LiteralPath (Join-Path $candidate $entry) -PathType Leaf)) { Stop-Install "The package does not contain $entry." }
    }
    # The compatibility package for AGEX installs carries agex.exe and AgexDesktop.exe for the AGEX installer; T-Rex does not
    # install them (the "agex" command below forwards to trex and says so). An older install record is replaced.
    foreach ($entry in 'agex.exe', 'AgexDesktop.exe', 'install.json') {
        $path = Join-Path $candidate $entry
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
    }
    $installed = ([IO.File]::ReadAllText((Join-Path $candidate "VERSION"))).Trim()
    if ($installed -notmatch '^\d+\.\d+\.\d+$') { Stop-Install "The package specifies an invalid version." }
    $script:TargetVersion = $installed
    [IO.File]::WriteAllText((Join-Path $candidate "agex.cmd"), "@echo off`r`necho agex is now trex 1>&2`r`n`"%~dp0trex.exe`" %*`r`n", [Text.Encoding]::ASCII)
    @{ product = "T-Rex"; version = $installed; repository = $Repository; source = $source; runtime = "win-$arch"; installed_at = (Get-Date).ToUniversalTime().ToString("o"); sha256 = $actual } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $candidate 'install.json') -Encoding UTF8

    Set-Step "close-processes"
    Close-ProcessesIn @($InstallDir)

    Set-Step "swap"
    Assert-NoReparsePoint $InstallDir
    if (Test-Path -LiteralPath $InstallDir) { [IO.Directory]::Move($InstallDir, $previous); $movedAside = $true }
    [IO.Directory]::Move($candidate, $InstallDir)
    $swapped = $true
    Write-Step "Installed T-Rex $installed to $InstallDir"

    # The new version must answer before the old one is removed.
    Set-Step "check-new-version"
    $cli = Join-Path $InstallDir "trex.exe"
    $versionOut = Join-Path $work "version.out"
    $probe = Start-Process -FilePath $cli -ArgumentList "version" -WorkingDirectory $InstallDir -NoNewWindow -PassThru -RedirectStandardOutput $versionOut -RedirectStandardError "$versionOut.err"
    $null = $probe.Handle
    if (-not $probe.WaitForExit(60000)) { try { $probe.Kill() } catch { }; Stop-Install "The new trex command did not answer." }
    $answer = "$(Get-Content -LiteralPath $versionOut -Raw -ErrorAction SilentlyContinue)".Trim()
    if ($probe.ExitCode -ne 0 -or $answer -notmatch [regex]::Escape($installed)) {
        Stop-Install "The new version did not start correctly (trex version exited with code $($probe.ExitCode))."
    }
    Write-Step "The new version answers: $($answer -split "`n" | Select-Object -First 1)"

    # "trex" opens the window and "T-Rex" resolves to T-Rex.exe: both must sit in the folder that goes on PATH.
    foreach ($entry in 'trex.exe', 'T-Rex.exe') {
        if (-not (Test-Path -LiteralPath (Join-Path $InstallDir $entry) -PathType Leaf)) { Stop-Install "$entry is not in $InstallDir after the install." }
    }
    # The install folder always goes on the user PATH (every install: downloaded, updated or moved). -NoPath is an explicit opt-out.
    if (-not $NoPath) {
        Set-Step "path"
        # Older T-Rex builds put a "bin" folder on PATH and a launcher in WindowsApps; retire both.
        Set-UserPath -Add $InstallDir -Remove @((Join-Path $InstallDir "bin"))
        $legacyLauncher = Join-Path $env:LOCALAPPDATA "Microsoft\WindowsApps\trex.cmd"
        if ((Test-Path -LiteralPath $legacyLauncher -PathType Leaf) -and ([IO.File]::ReadAllText($legacyLauncher) -match '(?i)-File "[^"]*\\(setup|trex)\.ps1"')) {
            $backup = Join-Path $dataRoot "backup\legacy-shims"
            New-Item -ItemType Directory -Path $backup -Force | Out-Null
            Copy-Item -LiteralPath $legacyLauncher -Destination $backup -Force
            Remove-Item -LiteralPath $legacyLauncher -Force
            Write-Step "Retired an old T-Rex launcher (backup kept)"
        }
        $env:Path = $env:Path.TrimEnd(';') + ';' + $InstallDir
        Write-Step "The trex command (T-Rex CLI) is ready in new terminals"
    }

    $desktop = Join-Path $InstallDir "T-Rex.exe"
    if (-not $NoShortcut) {
        Set-Step "shortcut"
        New-Item -ItemType Directory -Path $ShortcutFolder -Force | Out-Null
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
        $link.TargetPath = $desktop; $link.WorkingDirectory = $InstallDir; $link.Description = "T-Rex AI workspace"; $link.IconLocation = "$desktop,0"
        $link.Save()
        Write-Step "Start Menu shortcut: T-Rex"
        if ($isDefaultInstall) {
            # The first install only: an update never brings back a desktop shortcut the person removed. Neither part can fail the install.
            if (-not $movedAside -and -not $FromFolder -and -not (Test-Path -LiteralPath $desktopShortcutPath)) {
                try { Copy-Item -LiteralPath $shortcutPath -Destination $desktopShortcutPath; Write-Step "Desktop shortcut: T-Rex" } catch { Write-Step "No desktop shortcut: $($_.Exception.Message)" }
            }
            try { Set-InstalledApp $installed } catch { Write-Step "Not listed in Installed apps: $($_.Exception.Message)" }
        }
    }

    if (-not $NoLaunch) {
        Set-Step "launch"
        if ($ReadyFile) { Remove-Item -LiteralPath $ReadyFile -Force -ErrorAction SilentlyContinue }
        $started = Start-Process -FilePath $desktop -WorkingDirectory $InstallDir -PassThru
        $null = $started.Handle
        if ($ReadyFile) {
            # Health check: the new T-Rex process stays alive and writes the ready file with its own process id once its window is open.
            Set-Step "health-check"
            $deadline = [DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
            $ready = $false
            while (-not $ready) {
                if ($started.HasExited) { Stop-Install "The new version closed right after it started (exit code $($started.ExitCode))." }
                if (Test-Path -LiteralPath $ReadyFile -PathType Leaf) {
                    try { $ready = ([int](Get-Content -LiteralPath $ReadyFile -Raw | ConvertFrom-Json).pid -eq $started.Id) } catch { }
                }
                if (-not $ready) {
                    if ([DateTime]::UtcNow -gt $deadline) { Stop-Install "The new version started but did not report that it was ready within $ReadyTimeoutSeconds seconds." }
                    Start-Sleep -Milliseconds 250
                }
            }
            Write-Step "The new version is running"
        }
    }

    Set-Step "cleanup"
    $kept = $null
    if ($movedAside) {
        Assert-NoReparsePoint $previous
        if (Remove-Tree $previous) { Write-Step "Removed the previous version" }
        else { $kept = $previous; Write-Step "Could not remove the previous version yet; it stays in $previous and is removed on a later start." }
    }
    foreach ($stale in @(Get-ChildItem -LiteralPath $parent.FullName -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -like '.trex-old-*' -or $_.Name -like '.trex-failed-*' })) {
        if ($stale.FullName -ne $kept -and (Test-OwnedFolder $stale.FullName)) { [void](Remove-Tree $stale.FullName) }
    }

    # Retire an installation of the earlier product (own files only, identified by its install marker). A custom -InstallDir
    # (tests, side-by-side installs) never touches another installation unless -LegacyDir or -FromFolder names it.
    if ($FromFolder) { $LegacyDir = $FromFolder }
    $retire = $isDefaultInstall -or $PSBoundParameters.ContainsKey('LegacyDir') -or $FromFolder
    if ($retire -and ($LegacyDir -ine $InstallDir) -and (Test-Path -LiteralPath $LegacyDir -PathType Container)) {
        if (Test-OwnedFolder $LegacyDir) {
            try {
                Assert-NoReparsePoint $LegacyDir
                Close-ProcessesIn @($LegacyDir)
                if (-not $NoPath) { Set-UserPath -Add $InstallDir -Remove @($LegacyDir, (Join-Path $LegacyDir "bin")); Write-Step "Removed $LegacyDir from PATH" }
                if (Remove-Tree $LegacyDir) { Write-Step "Removed the old AGEX installation ($LegacyDir)" }
                else { Write-Step "Could not remove $LegacyDir yet (a file is in use). Delete it later; T-Rex no longer uses it." }
            }
            catch {
                $script:StopMessage = $null
                Write-Step "Could not retire the old AGEX installation: $($_.Exception.Message)"
            }
        }
        else { Write-Step "Left $LegacyDir in place: it has no install record from AGEX or T-Rex." }
    }
    if (-not $NoShortcut -and (Test-Path -LiteralPath $legacyShortcutPath)) {
        $target = Get-ShortcutTarget $legacyShortcutPath
        if ((Test-InFolder $target $InstallDir) -or (Test-InFolder $target $LegacyDir)) {
            Remove-Item -LiteralPath $legacyShortcutPath -Force
            Write-Step "Removed the old AGEX Start Menu shortcut"
        }
    }

    Write-Host "T-Rex $installed is installed." -ForegroundColor Green
    Write-Result $true "T-Rex $installed is installed." $kept
}
catch {
    $text = if ($script:StopMessage) { $script:StopMessage } else { $_.Exception.Message }
    $failedStep = $script:Step
    Write-Host "T-Rex: $text (step: $failedStep)" -ForegroundColor Red
    $restoredTo = $null
    # Put the previous version back. The new files move aside first so the original folder name is free again.
    try {
        if ($swapped) {
            foreach ($process in (Get-ProcessesIn @($InstallDir))) { try { $process.Kill(); [void]$process.WaitForExit(10000) } catch { } }
            $failedDir = Join-Path $parent.FullName ".trex-failed-$id"
            [IO.Directory]::Move($InstallDir, $failedDir)
            if ($movedAside -and (Test-Path -LiteralPath $previous -PathType Container)) { [IO.Directory]::Move($previous, $InstallDir); $restoredTo = $InstallDir }
            [void](Remove-Tree $failedDir)
        }
        elseif ($movedAside -and (Test-Path -LiteralPath $previous -PathType Container)) { [IO.Directory]::Move($previous, $InstallDir); $restoredTo = $InstallDir }
        elseif (Test-Path -LiteralPath $InstallDir -PathType Container) { $restoredTo = $InstallDir }
        if ($restoredTo -and ($swapped -or $movedAside)) { Write-Step "Put the previous version back in $restoredTo" }
    }
    catch {
        Write-Host "T-Rex: could not put the previous version back: $($_.Exception.Message)" -ForegroundColor Red
        if ($previous -and (Test-Path -LiteralPath $previous)) { $restoredTo = $previous; $text += " The previous version is in $previous." }
    }
    # Record the result before the previous version starts: it reads the result when it opens.
    $script:Step = $failedStep
    Write-Result $false $text $restoredTo
    # The in-app updater closed T-Rex: start the previous version again so the user is not left without it. It shows this failure.
    if ($appClosed -and -not $NoLaunch) {
        $relaunchFolder = if ($FromFolder -and (Test-Path -LiteralPath $FromFolder -PathType Container)) { $FromFolder } else { $restoredTo }
        if ($relaunchFolder) {
            $oldApp = @('T-Rex.exe', 'AgexDesktop.exe') | ForEach-Object { Join-Path $relaunchFolder $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
            if ($oldApp) { try { Start-Process -FilePath $oldApp -WorkingDirectory $relaunchFolder; Write-Step "Started the previous version again" } catch { } }
        }
    }
    $exitCode = 1
}
finally {
    if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Container)) {
        try { Assert-NoReparsePoint $candidate; Remove-Item -LiteralPath $candidate -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
    if ($work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    Stop-Log
}
exit $exitCode
