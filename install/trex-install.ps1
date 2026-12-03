# T-Rex installer for Windows (formerly T-Rex) (per user, no administrator rights).
#
# One-command install (PowerShell):
#   irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.ps1 -OutFile "$env:TEMP\trex-install.ps1"; powershell -ExecutionPolicy Bypass -File "$env:TEMP\trex-install.ps1"
#
# What it does:
#   1. Checks Windows 10/11 and the processor (x64 or ARM64).
#   2. Downloads the T-Rex package for this processor, SHA256SUMS.txt and its signature from GitHub Releases.
#   3. Verifies the signature of SHA256SUMS.txt with T-Rex's release key (ECDSA P-256, the key the app's updater uses),
#      then the package's SHA-256. Stops on any failure: a checksum file alone does not prove who published it.
#   4. Installs to %LOCALAPPDATA%\Programs\T-Rex, replacing only T-Rex's own files.
#   5. Adds the "trex" command to your user PATH and an "T-Rex" Start Menu shortcut.
#   6. Starts T-Rex.
# It never installs, changes or removes Codex, Antigravity, other agents or your projects.
#
# Other uses:
#   -Uninstall [-Purge]      remove T-Rex (and with -Purge also its settings and history)
#   -Package <zip> -ExpectedSha256 <hash>   install a package that was already downloaded and verified
[CmdletBinding()]
param(
    [string]$Version = "latest",
    [string]$Repository = "Abdullah-Dawoud/T-rex",
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\T-Rex"),
    [string]$Package,
    [string]$Checksums,
    [string]$ExpectedSha256,
    [int]$WaitForExit = 0,
    [switch]$NoLaunch,
    [switch]$NoShortcut,
    [switch]$NoPath,
    [switch]$Uninstall,
    [switch]$Purge
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

function Write-Step { param([string]$Text) Write-Host "  $Text" }
function Stop-Install { param([string]$Text) Write-Host "T-Rex: $Text" -ForegroundColor Red; exit 1 }
$InstallDir = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\', '/')
$parent = [IO.Directory]::GetParent($InstallDir)
if (-not $parent -or $InstallDir -eq $parent.Root.FullName.TrimEnd('\', '/')) { Stop-Install "Choose an installation subdirectory." }
$marker = Join-Path $InstallDir "install.json"
$shortcutPath = Join-Path ([Environment]::GetFolderPath("Programs")) "T-Rex.lnk"
$legacyShortcutPath = Join-Path ([Environment]::GetFolderPath("Programs")) "AGEX.lnk"
$dataRoot = if ($env:TREX_HOME) { $env:TREX_HOME } elseif ($env:TIREX_HOME) { $env:TIREX_HOME } elseif ($env:AGEX_HOME) { $env:AGEX_HOME } else { Join-Path $env:LOCALAPPDATA "Trex" }
$dataRoot = [IO.Path]::GetFullPath($dataRoot).TrimEnd('\', '/')
$compare = [StringComparison]::OrdinalIgnoreCase
if (("$dataRoot\").StartsWith("$InstallDir\", $compare) -or ("$InstallDir\").StartsWith("$dataRoot\", $compare)) {
    Stop-Install "Install and profile directories must be separate."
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

function Assert-NoReparsePoint([string]$Path) {
    for ($itemPath = $Path; $itemPath; $itemPath = [IO.Path]::GetDirectoryName($itemPath)) {
        $item = Get-Item -LiteralPath $itemPath -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { Stop-Install "Reparse points are unsupported in install paths: $itemPath" }
    }
}

function Test-OwnedInstall {
    if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) { return $false }
    Assert-NoReparsePoint $marker
    try { return ((Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json).product -in @("T-Rex", "AGEX")) }
    catch { return $false }
}

Assert-NoReparsePoint $InstallDir

function Stop-RunningAgex {
    foreach ($name in "T-Rex", "trex") {
        $exactPath = Join-Path $InstallDir "$name.exe"
        Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exactPath -and $_.Id -ne $PID } | ForEach-Object {
            Write-Step "Closing $($_.ProcessName)..."
            if ($_.MainWindowHandle -ne 0) { [void]$_.CloseMainWindow() }
            if (-not $_.WaitForExit(8000)) { Stop-Install "Close running T-Rex tasks before continuing." }
        }
    }
}

function Set-UserPath {
    param([string]$Add, [string[]]$Remove = @())
    $current = [Environment]::GetEnvironmentVariable("Path", "User")
    $parts = @($current -split ';' | Where-Object { $_ })
    $trimmed = { param($p) $p.TrimEnd('\') }
    $parts = @($parts | Where-Object { $entry = & $trimmed $_; -not ($Remove | Where-Object { (& $trimmed $_) -ieq $entry }) })
    if ($Add -and -not ($parts | Where-Object { (& $trimmed $_) -ieq (& $trimmed $Add) })) { $parts += $Add }
    $new = $parts -join ';'
    if ($new -ne $current) { [Environment]::SetEnvironmentVariable("Path", $new, "User") }
}

# ------------------------------------------------------------------ uninstall
if ($Uninstall) {
    Write-Host "T-Rex uninstall" -ForegroundColor Cyan
    if (-not (Test-OwnedInstall)) { Stop-Install "No T-Rex installation found in $InstallDir." }
    if ($Purge) { Assert-NoReparsePoint $dataRoot }
    Set-Location $env:TEMP
    Stop-RunningAgex
    if (-not $NoPath) { Set-UserPath -Remove @($InstallDir, (Join-Path $InstallDir "bin")) }
    if (Test-Path -LiteralPath $legacyShortcutPath) {
        $old = (New-Object -ComObject WScript.Shell).CreateShortcut($legacyShortcutPath)
        if ($old.TargetPath -and $old.TargetPath.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $legacyShortcutPath -Force; Write-Step "Replaced the old T-Rex Start Menu shortcut" }
    }
    if (-not $NoShortcut -and (Test-Path -LiteralPath $shortcutPath)) {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
        if ($link.TargetPath -and $link.TargetPath.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $shortcutPath -Force; Write-Step "Removed the Start Menu shortcut" }
    }
    if (-not $NoShortcut) {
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
    # A virus scanner or a process that just exited can hold a file for a moment; retry before giving up.
    for ($attempt = 1; ; $attempt++) {
        try { Remove-Item -LiteralPath $InstallDir -Recurse -Force; break }
        catch { if ($attempt -ge 8) { throw }; Start-Sleep -Seconds 2 }
    }
    Write-Step "Removed $InstallDir"
    if ($Purge) {
        if (Test-Path -LiteralPath $dataRoot) { Remove-Item -LiteralPath $dataRoot -Recurse -Force; Write-Step "Removed T-Rex settings and history ($dataRoot)" }
    }
    else { Write-Step "Your T-Rex settings and history were kept in $dataRoot (use -Purge to remove them)." }
    Write-Host "T-Rex was removed. Your agents and projects were not touched." -ForegroundColor Green
    exit 0
}

# -------------------------------------------------------------------- install
Write-Host "T-Rex installer" -ForegroundColor Cyan
if ([Environment]::OSVersion.Platform -ne "Win32NT") { Stop-Install "This installer is for Windows. On macOS or Linux use trex-install.sh." }
$os = [Environment]::OSVersion.Version
if ($os.Major -lt 10) { Stop-Install "Windows 10 or newer is required." }
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64" -or $env:PROCESSOR_ARCHITEW6432 -eq "ARM64") { "arm64" } elseif ([Environment]::Is64BitOperatingSystem) { "x64" } else { "" }
if (-not $arch) { Stop-Install "T-Rex needs 64-bit Windows (x64 or ARM64)." }
Write-Step ("Windows {0}.{1}, {2}" -f $os.Major, $os.Build, $arch)

if ($WaitForExit -gt 0) {
    $waiting = Get-Process -Id $WaitForExit -ErrorAction SilentlyContinue
    if ($waiting) { Write-Step "Waiting for T-Rex to close..."; [void]$waiting.WaitForExit(60000) }
}

$work = Join-Path $env:TEMP ("trex-install-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$candidate = $null
try {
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
        $wanted = "trex-$($info.tag_name.TrimStart('v'))-win-$arch.zip"
        $asset = @($info.assets | Where-Object { $_.name -eq $wanted })
        $sumAsset = @($info.assets | Where-Object { $_.name -eq "SHA256SUMS.txt" })
        $sigAsset = @($info.assets | Where-Object { $_.name -eq "SHA256SUMS.txt.sig" })
        if (-not $asset.Count) { Stop-Install "The release $($info.tag_name) has no package for Windows $arch ($wanted)." }
        if (-not $sumAsset.Count) { Stop-Install "The release $($info.tag_name) has no checksum file, so it will not be installed." }
        if (-not $sigAsset.Count) { Stop-Install "The release $($info.tag_name) has no signed checksum file, so it will not be installed." }
        $zip = Join-Path $work $wanted
        $Checksums = Join-Path $work "SHA256SUMS.txt"
        Write-Step "Downloading T-Rex $($info.tag_name) for $arch..."
        Invoke-WebRequest -Uri $asset[0].browser_download_url -OutFile $zip -UseBasicParsing
        Invoke-WebRequest -Uri $sumAsset[0].browser_download_url -OutFile $Checksums -UseBasicParsing
        $signatureFile = "$Checksums.sig"
        Invoke-WebRequest -Uri $sigAsset[0].browser_download_url -OutFile $signatureFile -UseBasicParsing
        # Authenticity first: the checksum list must carry T-Rex's release signature.
        if (-not (Test-ReleaseSignature ([IO.File]::ReadAllBytes($Checksums)) ([IO.File]::ReadAllBytes($signatureFile)))) {
            Stop-Install "The release signature is not valid. The download may be altered; nothing was installed."
        }
        Write-Step "Release signature verified"
        $source = "github:$Repository@$($info.tag_name)"
    }

    # Verify before anything is extracted or run.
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
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if ($actual -ne $expected.ToUpperInvariant()) { Stop-Install "Checksum mismatch for $name. The download may be damaged or altered; nothing was installed." }
    Write-Step "Checksum verified (SHA-256 $($actual.Substring(0, 16))...)"

    if (Test-Path -LiteralPath $InstallDir) {
        if (-not (Test-Path -LiteralPath $InstallDir -PathType Container) -or
            (-not (Test-OwnedInstall) -and @(Get-ChildItem -LiteralPath $InstallDir -Force).Count)) {
            Stop-Install "$InstallDir exists and is not an owned installation. Choose another directory."
        }
    }
    New-Item -ItemType Directory -Path $parent.FullName -Force | Out-Null
    $id = [Guid]::NewGuid().ToString('N')
    $candidate = (New-Item -ItemType Directory -Path (Join-Path $parent.FullName ".trex-new-$id")).FullName
    $previous = Join-Path $parent.FullName ".trex-old-$id"
    Expand-Archive -LiteralPath $zip -DestinationPath $candidate
    foreach ($entry in 'trex.exe', 'T-Rex.exe', 'VERSION') {
        if (-not (Test-Path -LiteralPath (Join-Path $candidate $entry) -PathType Leaf)) { Stop-Install "The package does not contain $entry." }
    }
    $installed = ([IO.File]::ReadAllText((Join-Path $candidate "VERSION"))).Trim()
    if ($installed -notmatch '^\d+\.\d+\.\d+$') { Stop-Install "The package specifies an invalid version." }
    @{ product = "T-Rex"; version = $installed; repository = $Repository; source = $source; runtime = "win-$arch"; installed_at = (Get-Date).ToUniversalTime().ToString("o"); sha256 = $actual } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $candidate 'install.json') -Encoding UTF8
    Stop-RunningAgex
    Assert-NoReparsePoint $InstallDir
    if (Test-Path -LiteralPath $InstallDir) { [IO.Directory]::Move($InstallDir, $previous) }
    try { [IO.Directory]::Move($candidate, $InstallDir) }
    catch {
        if (Test-Path -LiteralPath $previous -PathType Container) { [IO.Directory]::Move($previous, $InstallDir) }
        throw
    }
    if (Test-Path -LiteralPath $previous -PathType Container) {
        Assert-NoReparsePoint $previous
        Remove-Item -LiteralPath $previous -Recurse -Force
    }
    Write-Step "Installed T-Rex $installed to $InstallDir"

    # Retire an install made under the old product name (own files only, identified by its install marker).
    $legacyDir = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA "Programs\AGEX")).TrimEnd('\', '/')
    $legacyMarker = Join-Path $legacyDir "install.json"
    # Only a default-location install replaces the old default-location product. A custom -InstallDir (tests, side-by-side
    # installs) never touches another installation.
    $defaultInstall = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA "Programs\T-Rex")).TrimEnd('\', '/')
    if (($InstallDir -ieq $defaultInstall) -and ($legacyDir -ine $InstallDir) -and (Test-Path -LiteralPath $legacyMarker -PathType Leaf)) {
        try {
            if ((Get-Content -LiteralPath $legacyMarker -Raw | ConvertFrom-Json).product -in @("AGEX", "T-Rex")) {
                foreach ($name in "AgexDesktop", "agex", "T-Rex", "trex") {
                    Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$legacyDir\", $compare) -and $_.Id -ne $PID } | ForEach-Object {
                        if ($_.MainWindowHandle -ne 0) { [void]$_.CloseMainWindow() }
                        [void]$_.WaitForExit(8000)
                    }
                }
                Assert-NoReparsePoint $legacyDir
                if (-not $NoPath) { Set-UserPath -Add $InstallDir -Remove @($legacyDir) }
                Remove-Item -LiteralPath $legacyDir -Recurse -Force
                Write-Step "Removed the old AGEX installation ($legacyDir)"
            }
        } catch { Write-Step "Could not remove the old AGEX installation: $($_.Exception.Message)" }
    }

    if (-not $NoPath) {
        # Older T-Rex builds put a "bin" folder on PATH and a launcher in WindowsApps; retire both.
        Set-UserPath -Add $InstallDir -Remove @((Join-Path $InstallDir "bin"))
        $legacy = Join-Path $env:LOCALAPPDATA "Microsoft\WindowsApps\trex.cmd"
        if ((Test-Path -LiteralPath $legacy -PathType Leaf) -and ([IO.File]::ReadAllText($legacy) -match '(?i)-File "[^"]*\\(setup|trex)\.ps1"')) {
            $backup = Join-Path $dataRoot "backup\legacy-shims"
            New-Item -ItemType Directory -Path $backup -Force | Out-Null
            Copy-Item -LiteralPath $legacy -Destination $backup -Force
            Remove-Item -LiteralPath $legacy -Force
            Write-Step "Retired an old T-Rex launcher (backup kept)"
        }
        $env:Path = $env:Path.TrimEnd(';') + ';' + $InstallDir
        Write-Step "The trex command (T-Rex CLI) is ready (open a new terminal to use it)"
    }
    $desktop = Join-Path $InstallDir "T-Rex.exe"
    if (Test-Path -LiteralPath $legacyShortcutPath) {
        $old = (New-Object -ComObject WScript.Shell).CreateShortcut($legacyShortcutPath)
        if ($old.TargetPath -and $old.TargetPath.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $legacyShortcutPath -Force; Write-Step "Replaced the old T-Rex Start Menu shortcut" }
    }
    if (-not $NoShortcut -and (Test-Path -LiteralPath $desktop)) {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
        $link.TargetPath = $desktop; $link.WorkingDirectory = $InstallDir; $link.Description = "T-Rex AI workspace"; $link.IconLocation = "$desktop,0"
        $link.Save()
        Write-Step "Start Menu shortcut: T-Rex"
    }
    Write-Host "T-Rex is installed." -ForegroundColor Green
    if (-not $NoLaunch -and (Test-Path -LiteralPath $desktop)) { Start-Process -FilePath $desktop }
}
finally {
    if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Container)) {
        Assert-NoReparsePoint $candidate
        Remove-Item -LiteralPath $candidate -Recurse -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
