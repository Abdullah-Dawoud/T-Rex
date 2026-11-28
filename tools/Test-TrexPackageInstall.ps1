[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package)

$ErrorActionPreference = 'Stop'
$archive = Get-Item -LiteralPath $Package
if ($archive.PSIsContainer) { throw 'Provide a built release archive.' }
$hash = (Get-FileHash -LiteralPath $archive.FullName -Algorithm SHA256).Hash
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('trex-install-smoke-' + [Guid]::NewGuid().ToString('N')))
$app = Join-Path $root.FullName $(if ($IsMacOS) { 'T-Rex.app' } else { 'app' })
$profile = New-Item -ItemType Directory -Path (Join-Path $root.FullName 'profile')
$sentinel = Join-Path $profile.FullName 'profile-preserved.txt'
[IO.File]::WriteAllText($sentinel, 'preserve this profile')
$originalProfile = $env:TREX_HOME
$env:TREX_HOME = $profile.FullName

function Invoke-Install([string]$ExpectedHash, [switch]$Uninstall) {
    if ($IsWindows) {
        $installer = Join-Path $PSScriptRoot '../install/trex-install.ps1'
        $arguments = @('-InstallDir', $app, '-NoLaunch', '-NoPath', '-NoShortcut')
        if ($Uninstall) { $arguments += '-Uninstall' }
        else { $arguments += @('-Package', $archive.FullName, '-ExpectedSha256', $ExpectedHash) }
        & pwsh -NoProfile -File $installer @arguments | Out-Host
    }
    else {
        $installer = Join-Path $PSScriptRoot '../install/trex-install.sh'
        $arguments = @('--install-dir', $app, '--no-launch')
        if ($Uninstall) { $arguments += '--uninstall' }
        else { $arguments += @('--package', $archive.FullName, '--sha256', $ExpectedHash) }
        & sh $installer @arguments | Out-Host
    }
    return $LASTEXITCODE
}

try {
    if ((Invoke-Install $hash) -ne 0) { throw 'The production installer failed.' }
    $relative = if ($IsWindows) { 'T-Rex.exe' } elseif ($IsMacOS) { 'Contents/MacOS/T-Rex' } else { 'T-Rex' }
    $desktop = Join-Path $app $relative
    $initial = (Get-FileHash -LiteralPath $desktop -Algorithm SHA256).Hash
    if ((Invoke-Install ('0' * 64)) -eq 0 -or (Get-FileHash -LiteralPath $desktop -Algorithm SHA256).Hash -ne $initial) {
        throw 'An invalid archive checksum replaced the installed desktop.'
    }
    if ((Invoke-Install $hash) -ne 0) { throw 'The installer could not replace its existing payload.' }
    if ($IsMacOS) {
        & codesign --verify --deep --strict $app
        if ($LASTEXITCODE -ne 0) { throw 'The installed macOS bundle lost its signature.' }
    }
    & (Join-Path $PSScriptRoot 'Test-TrexDesktopStartup.ps1') -Executable $desktop
    if ((Invoke-Install -Uninstall) -ne 0 -or (Test-Path -LiteralPath $app) -or [IO.File]::ReadAllText($sentinel) -cne 'preserve this profile') {
        throw 'Uninstall failed to remove the payload or preserve the profile.'
    }
    Write-Output 'Installer lifecycle passed: install, bad-checksum rejection, reinstall, native launch and profile-preserving uninstall.'
}
finally { $env:TREX_HOME = $originalProfile }
