# Builds T-Rex release packages. Public archive names and apphost names retain
# the formats expected by existing installers and update clients.
#
#   pwsh tools/build-release.ps1                          # packages for this OS
#   pwsh tools/build-release.ps1 -Runtime osx-arm64,osx-x64  # on macOS
#
# Output in dist/:
#   trex-<version>-win-x64.zip / win-arm64.zip      app folder (desktop + trex command)
#   trex-<version>-osx-arm64.zip / osx-x64.zip      T-Rex.app bundle
#   trex-<version>-linux-x64.tar.gz / linux-arm64   app folder
#   agex-<version>-win-*.zip, linux-*.tar.gz        compatibility packages for AGEX installs (tools/New-CompatPackage.ps1)
#   T-Rex-Setup.exe                                 Windows: open it and T-Rex is installed (install/setup, built on Windows)
#   trex-install.ps1, trex-install.sh               one-command installers
#   skills-catalog.json                             curated skill catalog
#   SHA256SUMS.txt                                  checksums of everything above
#
# The Windows packages carry Spino's tools (tools/add-spino.ps1), which needs a 64-bit Python 3.12 on PATH; -NoSpino leaves them out.
#
# Build on each target OS. macOS packaging needs native signing and disk image
# tools. Signing is required: without the signing credentials the build fails
# and names what is missing. -Unsigned builds unsigned development packages
# (an ad-hoc signature on macOS) and says "UNSIGNED"; never publish those.
[CmdletBinding()]
param(
    [string[]]$Runtime,
    [string]$Configuration = "Release",
    [string]$Output,
    [string[]]$Sources,
    [switch]$SkipTests,
    [switch]$NoSpino,
    # A folder that keeps the downloads of Spino's parts between builds on one computer.
    [string]$SpinoCache,
    [switch]$Unsigned
)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $Output) { $Output = Join-Path $root "dist" }
$version = ([IO.File]::ReadAllText((Join-Path $root "VERSION"))).Trim()
$isWin = if ($null -ne $IsWindows) { $IsWindows } else { [Environment]::OSVersion.Platform -match 'Win' }
$fallbackSdk = if ($isWin) { '.dotnet/dotnet.exe' } else { '.dotnet/dotnet' }
$dotnet = if ($env:DOTNET_EXE) { $env:DOTNET_EXE } elseif (Get-Command dotnet -ErrorAction SilentlyContinue) { "dotnet" } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) $fallbackSdk }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
# Avalonia's build tooling otherwise sends anonymous build telemetry.
$env:AVALONIA_TELEMETRY_OPTOUT = "1"

$targetOs = if ($IsMacOS) { "osx" } elseif ($IsLinux) { "linux" } elseif ($isWin) { "win" } else { throw 'Unsupported build host.' }
$Runtime = @($Runtime | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
if (-not $Runtime) {
    $arch = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq "Arm64") { "arm64" } else { "x64" }
    $Runtime = @("$targetOs-$arch")
}
foreach ($rid in $Runtime) {
    if ($rid -cnotmatch "^$targetOs-(x64|arm64)$") { throw "Build $rid on its native operating system." }
}
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION must contain a numeric major, minor, and patch.' }
$restoreArguments = @(foreach ($s in @($Sources)) { if ($s) { '--source'; $s } })

New-Item -ItemType Directory -Path $Output -Force | Out-Null
$Output = (Resolve-Path $Output).Path
$staging = (New-Item -ItemType Directory -Path (Join-Path $Output ('.staging-' + [Guid]::NewGuid().ToString('N')))).FullName
if ([IO.Directory]::GetParent($staging).FullName -cne $Output) { throw 'Unexpected release staging path.' }

if (-not $SkipTests) {
    # Both suites gate the release, as in CI: the core tests and the desktop tests (UI projections, the home live view, the visual suites).
    foreach ($suite in "tests/Trex.Tests", "tests/Trex.Desktop.Tests") {
        Write-Host "Running tests: $suite..."
        & $dotnet restore (Join-Path $root $suite) @restoreArguments --nologo
        if ($LASTEXITCODE -ne 0) { throw "Test restore failed for $suite; no package was built." }
        & $dotnet test (Join-Path $root $suite) -c $Configuration --no-restore --nologo
        if ($LASTEXITCODE -ne 0) { throw "Tests failed in $suite; no package was built." }
    }
}

function Copy-Common([string]$Target) {
    foreach ($file in "LICENSE", "THIRD_PARTY_NOTICES.md", "VERSION") { Copy-Item (Join-Path $root $file) $Target }
    $install = New-Item -ItemType Directory -Path (Join-Path $Target "install") -Force
    Copy-Item (Join-Path $root "install/trex-install.ps1") $install
    Copy-Item (Join-Path $root "install/trex-install.sh") $install
}

function Publish-App([string]$Rid, [string]$Target) {
    foreach ($project in "src/Trex.Desktop", "src/Trex.Cli") {
        # Publish restores for itself: the ReadyToRun compiler and runtime packs are only restored when restore and publish see the same properties.
        & $dotnet publish (Join-Path $root $project) -c $Configuration -r $Rid --self-contained true @restoreArguments -o $Target --nologo -v quiet -p:TrexReleaseAssets=true -p:DebugType=none -p:GenerateDocumentationFile=false
        if ($LASTEXITCODE -ne 0) { throw "Publishing $project for $Rid failed." }
    }
    # Native packages (SkiaSharp, HarfBuzz) bring their own debug symbols: about 27 MB nobody running the app needs.
    Get-ChildItem $Target -Recurse -File -Filter '*.pdb' | Remove-Item -Force
}

function New-MacIcon([string]$Target) {
    $iconset = New-Item -ItemType Directory -Path (Join-Path $staging (([Guid]::NewGuid().ToString('N')) + '.iconset'))
    $mark = Join-Path $root 'src/Trex.Desktop/Assets/trex-512.png'
    foreach ($size in 16, 32, 128, 256, 512) {
        foreach ($scale in 1, 2) {
            $pixels = $size * $scale
            $suffix = if ($scale -eq 2) { '@2x' } else { '' }
            $name = "icon_${size}x${size}$suffix.png"
            & sips -z $pixels $pixels $mark --out (Join-Path $iconset.FullName $name) | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Could not create the T-Rex macOS icon.' }
        }
    }
    & iconutil -c icns $iconset.FullName -o $Target
    if ($LASTEXITCODE -ne 0) { throw 'Could not write the T-Rex macOS icon.' }
}

$macSignArguments = @(if ($Unsigned) { '--unsigned' })
if ($Unsigned) { Write-Host "Building UNSIGNED development packages. Do not publish them." }

$artifacts = [System.Collections.Generic.List[string]]::new()
# The same Spino tools go into every Windows package, so they are put together once.
$spino = $null
if ($targetOs -eq 'win' -and -not $NoSpino) {
    Write-Host "Preparing Spino's tools..."
    $spino = (New-Item -ItemType Directory -Path (Join-Path $staging 'spino-parts')).FullName
    & (Join-Path $root 'tools/add-spino.ps1') -App $spino -Cache $SpinoCache
}
foreach ($rid in $Runtime) {
    Write-Host "Building $rid..."
    $name = "trex-$version-$rid"
    if ($rid.StartsWith("osx")) {
        $bundle = Join-Path $staging "$rid/T-Rex.app"
        $macos = Join-Path $bundle "Contents/MacOS"
        $resources = New-Item -ItemType Directory -Path (Join-Path $bundle "Contents/Resources") -Force
        Publish-App $rid $macos
        Copy-Common $macos
        New-MacIcon (Join-Path $resources.FullName "trex.icns")
        $plist = @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>T-Rex</string>
  <key>CFBundleDisplayName</key><string>T-Rex</string>
  <key>CFBundleIdentifier</key><string>com.agex.desktop</string>
  <key>CFBundleExecutable</key><string>T-Rex</string>
  <key>CFBundleIconFile</key><string>trex.icns</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>Copyright (c) T-Rex contributors. Licensed under the MIT License.</string>
</dict>
</plist>
"@
        [IO.File]::WriteAllText((Join-Path $bundle "Contents/Info.plist"), $plist, [Text.UTF8Encoding]::new($false))
        $archive = Join-Path $Output "$name.zip"
        & sh (Join-Path $root "tools/sign-macos.sh") app $bundle @macSignArguments
        if ($LASTEXITCODE -ne 0) { throw "Signing failed for $rid." }
        $archiveCandidate = Join-Path $staging "$name.zip"
        & ditto -c -k --sequesterRsrc --keepParent $bundle $archiveCandidate
        if ($LASTEXITCODE -ne 0) { throw "Archive creation failed for $rid." }
        $dmgCandidate = Join-Path $staging "$name.dmg"
        & hdiutil create -volname "T-Rex" -srcfolder (Split-Path $bundle) -format UDZO $dmgCandidate | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Disk image creation failed for $rid." }
        & sh (Join-Path $root "tools/sign-macos.sh") dmg $dmgCandidate @macSignArguments
        if ($LASTEXITCODE -ne 0) { throw "Disk image signing or notarization failed for $rid." }
        $dmg = Join-Path $Output "$name.dmg"
        Move-Item -LiteralPath $dmgCandidate -Destination $dmg -Force
        $artifacts.Add($dmg)
    }
    else {
        $app = Join-Path $staging "$rid/trex"
        Publish-App $rid $app
        Copy-Common $app
        if ($rid.StartsWith("linux")) {
            Copy-Item (Join-Path $root "src/Trex.Desktop/Assets/trex-256.png") (Join-Path $app "trex.png")
            $archive = Join-Path $Output "$name.tar.gz"
            $archiveCandidate = Join-Path $staging "$name.tar.gz"
            & tar -czf $archiveCandidate -C (Split-Path $app) (Split-Path $app -Leaf)
            if ($LASTEXITCODE -ne 0) { throw "tar failed for $rid." }
        }
        else {
            if ($spino) { Copy-Item -Path (Join-Path $spino '*') -Destination $app -Recurse }
            & (Join-Path $root "tools/sign-windows.ps1") -Folder $app -Unsigned:$Unsigned
            if ($LASTEXITCODE -ne 0) { throw "Authenticode signing failed for $rid." }
            $archive = Join-Path $Output "$name.zip"
            $archiveCandidate = Join-Path $staging "$name.zip"
            Compress-Archive -Path (Join-Path $app "*") -DestinationPath $archiveCandidate
        }
        # Installs of the earlier product (AGEX) download agex-<version>-<rid>; see tools/New-CompatPackage.ps1.
        $compat = & (Join-Path $root "tools/New-CompatPackage.ps1") -AppFolder $app -Runtime $rid -Version $version -Output $staging
        $compatTarget = Join-Path $Output (Split-Path $compat -Leaf)
        Move-Item -LiteralPath $compat -Destination $compatTarget -Force
        $artifacts.Add($compatTarget)
    }
    Move-Item -LiteralPath $archiveCandidate -Destination $archive -Force
    $artifacts.Add($archive)
}

if ($targetOs -eq 'win') {
    $setup = Join-Path $staging 'setup'
    & $dotnet build (Join-Path $root 'install/setup/TrexSetup.csproj') -c Release @restoreArguments -o $setup --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Building T-Rex-Setup.exe failed.' }
    $setupOnly = (New-Item -ItemType Directory -Path (Join-Path $staging 'setup-signed')).FullName
    Copy-Item (Join-Path $setup 'T-Rex-Setup.exe') $setupOnly
    & (Join-Path $root "tools/sign-windows.ps1") -Folder $setupOnly -Unsigned:$Unsigned
    if ($LASTEXITCODE -ne 0) { throw 'Authenticode signing failed for T-Rex-Setup.exe.' }
    $target = Join-Path $Output 'T-Rex-Setup.exe'
    Move-Item -LiteralPath (Join-Path $setupOnly 'T-Rex-Setup.exe') -Destination $target -Force
    $artifacts.Add($target)
}

foreach ($file in "install/trex-install.ps1", "install/trex-install.sh", "src/Trex.Core/Skills/skills-catalog.json") {
    $target = Join-Path $Output (Split-Path $file -Leaf)
    Copy-Item (Join-Path $root $file) $target -Force
    $artifacts.Add($target)
}

# Checksums for every artifact in dist/ (existing packages from other runs included).
$lines = Get-ChildItem $Output -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" -and $_.Name -ne "SHA256SUMS.txt.sig" } | Sort-Object Name | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[IO.File]::WriteAllText((Join-Path $Output "SHA256SUMS.txt"), ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
Remove-Item $staging -Recurse -Force
Write-Host "Packages in $Output"
Get-ChildItem $Output -File | ForEach-Object { "  {0,-40} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB) }
