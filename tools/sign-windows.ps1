# Authenticode-signs the T-Rex executables in a staged Windows app folder.
#
#   tools/sign-windows.ps1 -Folder <staged app folder>             # signed build: credentials required
#   tools/sign-windows.ps1 -Folder <staged app folder> -Unsigned   # development build: nothing is signed
#
# Needs WINDOWS_CERT_PFX_BASE64 (the code-signing certificate as base64 PFX) and
# WINDOWS_CERT_PASSWORD. Without them the script fails and names what is missing,
# so a build that was meant to be signed can never pass as one. -Unsigned is the
# only way to build without signing, and it says "UNSIGNED" in the output.
param(
    [Parameter(Mandatory)][string]$Folder,
    [switch]$Unsigned
)
$ErrorActionPreference = "Stop"
if ($Unsigned) {
    Write-Host "UNSIGNED development build: Authenticode signing was not requested. Do not publish these packages."
    exit 0
}
$missing = @("WINDOWS_CERT_PFX_BASE64", "WINDOWS_CERT_PASSWORD" | Where-Object { -not [Environment]::GetEnvironmentVariable($_) })
if ($missing.Count -gt 0) {
    Write-Host "Authenticode signing failed: $($missing -join ' and ') not set. Set the signing credentials, or pass -Unsigned for an unsigned development build."
    exit 1
}
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $signtool) { Write-Host "Authenticode signing failed: signtool.exe not found (install the Windows SDK)."; exit 1 }
$temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$pfx = Join-Path $temp ("trex-signing-" + [Guid]::NewGuid().ToString("N") + ".pfx")
[IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:WINDOWS_CERT_PFX_BASE64))
try {
    $programs = @("T-Rex.exe", "trex.exe", "T-Rex-Setup.exe" | Where-Object { Test-Path -LiteralPath (Join-Path $Folder $_) -PathType Leaf })
    if ($programs.Count -eq 0) { Write-Host "Authenticode signing failed: $Folder has no T-Rex program."; exit 1 }
    foreach ($exe in $programs) {
        & $signtool.FullName sign /fd SHA256 /f $pfx /p $env:WINDOWS_CERT_PASSWORD /tr http://timestamp.digicert.com /td SHA256 (Join-Path $Folder $exe)
        if ($LASTEXITCODE -ne 0) { Write-Host "Authenticode signing failed: signtool could not sign $exe."; exit 1 }
    }
}
finally { Remove-Item $pfx -Force -ErrorAction SilentlyContinue }
Write-Host "Signed $($programs -join ', ') with Authenticode."
exit 0
