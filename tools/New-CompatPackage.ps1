# Builds the compatibility package that installs of the earlier product (AGEX) download as agex-<version>-<rid>.
#
# The AGEX installer that those installs run cannot be changed (it ships inside them; see install/agex-install.ps1 and
# install/agex-install.sh in the AGEX history, last changed in commit 72e32b5). It verifies the package's SHA-256 against
# SHA256SUMS.txt, then requires:
#   Windows: agex.exe at the top of the zip; it copies every file into %LOCALAPPDATA%\Programs\AGEX, reads VERSION,
#            writes install.json, and starts AgexDesktop.exe.
#   Linux:   a top folder "agex" in the tar.gz; it moves it to ~/.local/share/agex/app, runs chmod on "agex" and
#            "AgexDesktop", links ~/.local/bin/agex to "agex", reads VERSION, and starts "AgexDesktop".
# This package is the full T-Rex app plus copies of its two program launchers under those names. A .NET app launcher
# loads the program assembly named inside it, not one named after its own file, so agex(.exe) runs the trex command and
# AgexDesktop(.exe) runs T-Rex. Copies of signed launchers stay signed. On its first start from the AGEX folder, T-Rex
# moves itself to its own folder with the installer in this package (UpdateService.StartLegacyMigration).
# macOS is not covered: the AGEX installer expects AGEX.app, and renaming or adding files to the signed T-Rex.app bundle
# would need a new signature and notarization in the macOS build job. tools/release-names.sh therefore publishes no macOS legacy name.
#
#   pwsh tools/New-CompatPackage.ps1 -AppFolder <published app folder> -Runtime win-x64 -Version 2.6.12 -Output dist
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$AppFolder,
    [Parameter(Mandatory = $true)][string]$Runtime,
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Output
)
$ErrorActionPreference = "Stop"
if ($Runtime -cnotmatch '^(win|linux)-(x64|arm64)$') { throw "A compatibility package exists only for Windows and Linux, not $Runtime." }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version $Version." }
$windows = $Runtime.StartsWith("win")
$suffix = if ($windows) { ".exe" } else { "" }
foreach ($file in "trex$suffix", "T-Rex$suffix", "VERSION") {
    if (-not (Test-Path -LiteralPath (Join-Path $AppFolder $file) -PathType Leaf)) { throw "The app folder has no $file." }
}
$work = Join-Path ([IO.Path]::GetTempPath()) ("trex-compat-" + [Guid]::NewGuid().ToString("N"))
$folder = Join-Path $work "agex"
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    Copy-Item -LiteralPath $AppFolder -Destination $folder -Recurse
    Copy-Item -LiteralPath (Join-Path $folder "trex$suffix") -Destination (Join-Path $folder "agex$suffix")
    Copy-Item -LiteralPath (Join-Path $folder "T-Rex$suffix") -Destination (Join-Path $folder "AgexDesktop$suffix")
    New-Item -ItemType Directory -Path $Output -Force | Out-Null
    $Output = (Resolve-Path -LiteralPath $Output).Path
    if ($windows) {
        $archive = Join-Path $Output "agex-$Version-$Runtime.zip"
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
        Compress-Archive -Path (Join-Path $folder "*") -DestinationPath $archive
    }
    else {
        $archive = Join-Path $Output "agex-$Version-$Runtime.tar.gz"
        & tar -czf $archive -C $work agex
        if ($LASTEXITCODE -ne 0) { throw "tar failed for $Runtime." }
    }
    Write-Output $archive
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
