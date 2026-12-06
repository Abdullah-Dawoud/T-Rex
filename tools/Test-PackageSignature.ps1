# Fails unless a release package carries a real publisher signature, and records who signed it.
#
#   pwsh tools/Test-PackageSignature.ps1 -Package dist/trex-<version>-win-x64.zip -Report signatures/Windows.md
#   pwsh tools/Test-PackageSignature.ps1 -Package dist/trex-<version>-osx-arm64.zip -TeamId <team id> -Report signatures/macOS.md
#
# Windows: T-Rex.exe and trex.exe in the zip must have an Authenticode signature whose status is Valid and whose signer
# certificate has a subject. A missing, self-made or broken signature fails.
# macOS: T-Rex.app in the zip must be signed by a "Developer ID Application" authority with the expected Team ID (an ad-hoc
# signature has neither), and the DMG beside the zip must be accepted by Gatekeeper (spctl -t install) with a stapled
# notarization ticket.
# Each verified package adds one line to -Report: the signer, the certificate thumbprint or Team ID, and the notarization state.
# The release workflow puts these lines in the release notes. Nothing here reads or prints a credential.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Package,
    [string]$TeamId = "",
    [Parameter(Mandatory = $true)][string]$Report
)
$ErrorActionPreference = "Stop"
if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) { throw "Package not found: $Package" }
$name = Split-Path -Leaf $Package
$work = Join-Path ([IO.Path]::GetTempPath()) ("trex-signature-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null

function Invoke-Tool([string]$Program, [string[]]$Arguments) {
    # codesign and spctl write their details to stderr.
    $output = & $Program @Arguments 2>&1 | ForEach-Object { "$_" }
    return [pscustomobject]@{ Code = $LASTEXITCODE; Output = ($output -join "`n") }
}

try {
    if ($name -match '-win-(x64|arm64)\.zip$') {
        Expand-Archive -LiteralPath $Package -DestinationPath $work
        $signers = @()
        foreach ($exe in "T-Rex.exe", "trex.exe") {
            $path = Join-Path $work $exe
            if (-not (Test-Path -LiteralPath $path)) { throw "$name has no $exe." }
            $signature = Get-AuthenticodeSignature -LiteralPath $path
            $subject = if ($signature.SignerCertificate) { $signature.SignerCertificate.Subject } else { "" }
            if ($signature.Status -ne "Valid" -or [string]::IsNullOrWhiteSpace($subject)) {
                throw "$exe in $name has no valid publisher signature (status $($signature.Status)). Do not publish this package."
            }
            $signers += [pscustomobject]@{ Subject = $subject; Thumbprint = $signature.SignerCertificate.Thumbprint }
        }
        if (@($signers | Select-Object -ExpandProperty Thumbprint -Unique).Count -ne 1) { throw "T-Rex.exe and trex.exe in $name are signed by different certificates." }
        $line = "- ``$name``: T-Rex.exe and trex.exe are Authenticode-signed by $($signers[0].Subject) (certificate thumbprint $($signers[0].Thumbprint))."
    }
    elseif ($name -match '-osx-(x64|arm64)\.zip$') {
        if ([string]::IsNullOrWhiteSpace($TeamId)) { throw "A macOS package needs -TeamId, the Team ID its Developer ID signature must carry." }
        $extract = Invoke-Tool "ditto" @("-x", "-k", $Package, $work)
        if ($extract.Code -ne 0) { throw "Could not extract $name." }
        $app = Join-Path $work "T-Rex.app"
        $verify = Invoke-Tool "codesign" @("--verify", "--deep", "--strict", $app)
        if ($verify.Code -ne 0) { throw "T-Rex.app in $name fails codesign --verify: $($verify.Output)" }
        $details = Invoke-Tool "codesign" @("-dv", "--verbose=4", $app)
        $authority = ($details.Output -split "`n" | Where-Object { $_ -like "Authority=Developer ID Application*" } | Select-Object -First 1)
        $team = ($details.Output -split "`n" | Where-Object { $_ -like "TeamIdentifier=*" } | Select-Object -First 1)
        if (-not $authority) { throw "T-Rex.app in $name is not signed with a Developer ID Application certificate (an ad-hoc signature does not count)." }
        if ($team -cne "TeamIdentifier=$TeamId") { throw "T-Rex.app in $name carries $team, not the expected Team ID." }
        $dmg = [IO.Path]::ChangeExtension($Package, ".dmg")
        if (-not (Test-Path -LiteralPath $dmg)) { throw "$name has no DMG beside it to check for notarization." }
        $gatekeeper = Invoke-Tool "spctl" @("-a", "-vvv", "-t", "install", $dmg)
        if ($gatekeeper.Code -ne 0) { throw "Gatekeeper rejects $(Split-Path -Leaf $dmg): $($gatekeeper.Output)" }
        $staple = Invoke-Tool "xcrun" @("stapler", "validate", $dmg)
        if ($staple.Code -ne 0) { throw "$(Split-Path -Leaf $dmg) has no valid stapled notarization ticket." }
        $line = "- ``$name``: T-Rex.app is signed by $($authority.Substring('Authority='.Length)) (Team ID $TeamId); ``$(Split-Path -Leaf $dmg)`` is notarized, its ticket is stapled and Gatekeeper accepts it."
    }
    else { throw "Test-PackageSignature checks Windows and macOS packages only, not $name." }

    $folder = Split-Path -Parent $Report
    if ($folder) { New-Item -ItemType Directory -Force -Path $folder | Out-Null }
    Add-Content -LiteralPath $Report -Value $line -Encoding utf8
    Write-Host $line
}
finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
