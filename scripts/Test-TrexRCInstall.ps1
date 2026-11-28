[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$sandbox = [IO.Path]::GetFullPath((Join-Path $root '.tmp/trex-rc'))
. (Join-Path $PSScriptRoot 'Trex-RC.Common.ps1')
$fixtureRoot = Join-Path (Join-Path $sandbox 'harness-tests') ([Guid]::NewGuid().ToString('N'))
$package = Join-Path $fixtureRoot 'package'
$install = Join-Path $fixtureRoot 'install'
$profile = Join-Path $fixtureRoot 'profile'
if (-not $fixtureRoot.StartsWith($sandbox + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Test fixture escaped RC sandbox.' }
if (Test-Path -LiteralPath $fixtureRoot) { throw 'Unique test fixture unexpectedly exists.' }
New-Item -ItemType Directory -Path $package, $profile -Force | Out-Null
'T-Rex RC install harness fixture' | Set-Content -LiteralPath (Join-Path $fixtureRoot '.trex-harness-owned') -Encoding utf8

function Write-FixtureManifest([string]$Path, [string]$Version, [string]$Product = 'T-Rex') {
    $inventory = @(Get-ChildItem -LiteralPath $Path -File -Recurse -Force | Where-Object { $_.Name -ne 'trex-rc-manifest.json' } | ForEach-Object {
        [ordered]@{ path = (Get-RcRelativeFile $Path $_.FullName); size = [long]$_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    [ordered]@{ product = $Product; channel = 'private-review'; runtime = 'win-x64'; entrypoint = "$Product.exe"; version = $Version; files = $inventory } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Path 'trex-rc-manifest.json') -Encoding utf8
}

try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Trex-RC.Common.ps1') -Destination $package
    'fixture v1' | Set-Content -LiteralPath (Join-Path $package 'Trex.exe') -Encoding utf8
    'readme' | Set-Content -LiteralPath (Join-Path $package 'RC-README.txt') -Encoding utf8
    Write-FixtureManifest $package '1' 'T-Rex'
    Get-RcManifest $package | Out-Null
    & (Join-Path $PSScriptRoot 'Trex-Install-RC.ps1') -PackageRoot $package -InstallRoot $install -ProfileRoot $profile
    if ((Get-Content -LiteralPath (Join-Path $install 'Trex.exe') -Raw).Trim() -ne 'fixture v1') { throw 'Initial install payload mismatch.' }
    'retain-me' | Set-Content -LiteralPath (Join-Path $profile 'user-data.txt') -Encoding utf8

    Rename-Item -LiteralPath (Join-Path $package 'Trex.exe') -NewName 'T-Rex.exe'
    'fixture v2' | Set-Content -LiteralPath (Join-Path $package 'T-Rex.exe') -Encoding utf8
    Write-FixtureManifest $package '2'
    & (Join-Path $PSScriptRoot 'Trex-Install-RC.ps1') -PackageRoot $package -InstallRoot $install -ProfileRoot $profile
    if ((Get-Content -LiteralPath (Join-Path $install 'T-Rex.exe') -Raw).Trim() -ne 'fixture v2') { throw 'Upgrade payload mismatch.' }
    if (Test-Path -LiteralPath (Join-Path $install 'Trex.exe')) { throw 'Upgrade retained the legacy apphost.' }
    if ((Get-Content -LiteralPath (Join-Path $profile 'user-data.txt') -Raw).Trim() -ne 'retain-me') { throw 'Upgrade changed profile data.' }

    $tamper = Join-Path $package 'RC-README.txt'
    'tampered' | Set-Content -LiteralPath $tamper -Encoding utf8
    $rejected = $false
    try { & (Join-Path $PSScriptRoot 'Trex-Install-RC.ps1') -PackageRoot $package -InstallRoot $install -ProfileRoot $profile }
    catch { $rejected = $true }
    if (-not $rejected) { throw 'Installer accepted a package whose inventory hash changed.' }
    'readme' | Set-Content -LiteralPath $tamper -Encoding utf8
    Write-FixtureManifest $package '2'

    & (Join-Path $PSScriptRoot 'Trex-Uninstall-RC.ps1') -InstallRoot $install -ProfileRoot $profile
    if (Test-Path -LiteralPath $install) { throw 'Uninstall left install payload.' }
    if ((Get-Content -LiteralPath (Join-Path $profile 'user-data.txt') -Raw).Trim() -ne 'retain-me') { throw 'Uninstall changed profile data.' }

    $foreign = Join-Path $fixtureRoot 'foreign'
    New-Item -ItemType Directory -Path $foreign -Force | Out-Null
    'keep' | Set-Content -LiteralPath (Join-Path $foreign 'foreign.txt') -Encoding utf8
    $refused = $false
    try { & (Join-Path $PSScriptRoot 'Trex-Install-RC.ps1') -PackageRoot $package -InstallRoot $foreign -ProfileRoot $profile }
    catch { $refused = $true }
    if (-not $refused -or (Get-Content -LiteralPath (Join-Path $foreign 'foreign.txt') -Raw).Trim() -ne 'keep') { throw 'Installer did not preserve an unowned directory.' }
    Write-Host 'T-Rex RC install harness checks passed. Fixtures stayed in .tmp/trex-rc/harness-tests.'
}
finally {
    $fixtureMarker = Join-Path $fixtureRoot '.trex-harness-owned'
    if (Test-Path -LiteralPath $fixtureMarker) {
        if ((Get-Content -LiteralPath $fixtureMarker -Raw).Trim() -ne 'T-Rex RC install harness fixture') { throw 'Harness ownership marker mismatch; fixture preserved.' }
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
    }
}
