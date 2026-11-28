[CmdletBinding()]
param(
    [string]$Output = (Join-Path (Split-Path $PSScriptRoot -Parent) '.tmp/trex-rc/package'),
    [string]$Runtime = 'win-x64',
    [ValidatePattern('^\d+\.\d+\.\d+-rc\.\d+$')]
    [string]$CandidateVersion,
    [switch]$Refresh
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$baseVersion = ([IO.File]::ReadAllText((Join-Path $root 'VERSION'))).Trim()
if ($CandidateVersion -and !$CandidateVersion.StartsWith("$baseVersion-rc.", [StringComparison]::Ordinal)) {
    throw 'Candidate version must match the repository base version.'
}
$packageVersion = if ($CandidateVersion) { $CandidateVersion } else { $baseVersion }
. (Join-Path $PSScriptRoot 'Trex-RC.Common.ps1')
$sandbox = Get-RcFullPath (Join-Path $root '.tmp/trex-rc')
$outputPath = Get-RcFullPath $Output
if (-not $outputPath.StartsWith($sandbox + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Output must stay under $sandbox. No files were changed."
}
if ($Runtime -ne 'win-x64') { throw 'This review candidate supports win-x64 only.' }
$userProfile = $env:USERPROFILE
if ([string]::IsNullOrWhiteSpace($userProfile)) { throw 'USERPROFILE is not set. No SDK will be installed.' }
$dotnet = Join-Path $userProfile '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { throw "Existing .NET SDK executable missing: $dotnet. No SDK will be installed." }
$build = Get-RcFullPath (Join-Path $sandbox 'build')
$publish = Get-RcFullPath (Join-Path $build 'publish')
Assert-RcDisjointPaths $build $outputPath 'Build and package'
New-Item -ItemType Directory -Path $sandbox -Force | Out-Null
Assert-RcNoReparseAncestors $sandbox | Out-Null
if (Test-Path -LiteralPath $outputPath) {
    if (-not $Refresh) { throw "Package output already exists; inspect it before requesting -Refresh: $outputPath" }
    Get-RcManifest $outputPath | Out-Null
}
if (Test-Path -LiteralPath $build) {
    Assert-RcNoReparseAncestors $build | Out-Null
    $buildMarker = Join-Path $build '.trex-rc-build-owned'
    if (-not (Test-Path -LiteralPath $buildMarker -PathType Leaf) -or
        ((Assert-RcNoReparseAncestors $buildMarker) -and (Get-Content -LiteralPath $buildMarker -Raw).Trim() -ne 'T-Rex private RC isolated build output')) {
        throw "Build output exists without RC ownership marker; preserving it: $build"
    }
    $allowedBuildDirectories = @($publish, (Join-Path $build 'Trex.Core'), (Join-Path $build 'Trex.Desktop'), (Join-Path $build 'obj'))
    $existing = @(Get-ChildItem -LiteralPath $build -Force | Where-Object Name -ne '.trex-rc-build-owned')
    foreach ($item in $existing) {
        if ($item.FullName -notin $allowedBuildDirectories -or -not $item.PSIsContainer) {
            throw "Build output contains earlier artifacts; inspect and preserve them: $($item.FullName)"
        }
        Assert-RcNoReparseAncestors $item.FullName | Out-Null
        if ($item.FullName -ne $publish) { continue }
        $publishMarker = Join-Path $publish '.trex-rc-publish-owned'
        if (-not (Test-Path -LiteralPath $publishMarker -PathType Leaf)) { throw "Publish directory exists without RC ownership marker; preserving it: $publish" }
        Assert-RcNoReparseAncestors $publishMarker | Out-Null
        if ((Get-Content -LiteralPath $publishMarker -Raw).Trim() -ne 'T-Rex private RC isolated publish output') {
            throw "Publish directory has an invalid RC ownership marker; preserving it: $publish"
        }
    }
}
New-Item -ItemType Directory -Path ([IO.Directory]::GetParent($outputPath).FullName), $build, $publish -Force | Out-Null
Assert-RcNoReparseAncestors $publish | Out-Null
Assert-RcNoReparseAncestors $outputPath | Out-Null
'T-Rex private RC isolated build output' | Set-Content -LiteralPath (Join-Path $build '.trex-rc-build-owned') -Encoding utf8
'T-Rex private RC isolated publish output' | Set-Content -LiteralPath (Join-Path $publish '.trex-rc-publish-owned') -Encoding utf8

Write-Host 'Restoring T-Rex Desktop Windows x64 assets into isolated build configuration.'
& $dotnet restore (Join-Path $root 'src/Trex.Desktop/Trex.Desktop.csproj') --runtime $Runtime --source (Join-Path $root '.tmp/trex-terminal-packages') --source (Join-Path $userProfile '.nuget/packages') --disable-parallel --nologo `
    "-p:TirexReviewArtifacts=$build" '-p:TrexAllowAdditionalReviewOutput=true' '-p:TrexPortablePackage=true' '-p:NuGetAudit=false' '-p:UsedAvaloniaProducts='
if ($LASTEXITCODE -ne 0) { throw 'RID restore failed. Build output is preserved for inspection.' }
Write-Host 'Publishing T-Rex Desktop for Windows x64. No installed application is changed.'
& $dotnet publish (Join-Path $root 'src/Trex.Desktop/Trex.Desktop.csproj') -c Release -r $Runtime --self-contained true --no-restore -o $publish --nologo -v quiet -m:1 `
    "-p:TirexReviewArtifacts=$build" "-p:InformationalVersion=$packageVersion" '-p:TrexAllowAdditionalReviewOutput=true' '-p:TrexPortablePackage=true' '-p:DebugType=none' '-p:GenerateDocumentationFile=false' '-p:UsedAvaloniaProducts='
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed. Build output is preserved for inspection.' }

$apphost = Join-Path $publish 'T-Rex.exe'
$publicHost = Join-Path $publish 'T-Rex.exe'
if (Test-Path -LiteralPath $apphost -PathType Leaf) {
    Move-Item -LiteralPath $apphost -Destination $publicHost -Force
} elseif (-not (Test-Path -LiteralPath $publicHost -PathType Leaf)) {
    throw 'Publish output lacks its T-Rex.exe/T-Rex.exe apphost.'
}
if (-not (Test-Path -LiteralPath (Join-Path $publish 'T-Rex.dll'))) { throw 'Internal T-Rex.dll compatibility host missing.' }

# Keep Windows runtime files only. `.bin` is excluded so opaque model data cannot enter the package.
$allowed = @('.exe', '.dll', '.dat')
$legacyHost = Join-Path $publish 'Trex.exe'
$files = @(Get-ChildItem -LiteralPath $publish -File -Recurse -Force | Where-Object FullName -ne $legacyHost)
foreach ($file in $files) {
    $ext = [IO.Path]::GetExtension($file.Name).ToLowerInvariant()
    if ($file.Name -in @('.trex-rc-publish-owned', 'createdump.exe') -or $ext -in @('.pdb', '.lib')) { continue }
    $hostManifest = $file.Name -in @('T-Rex.deps.json', 'T-Rex.runtimeconfig.json')
    if ($ext -notin $allowed -and -not $hostManifest) { throw "Unexpected publish file requires review: $($file.Name)" }
    if ($file.Length -gt 100MB -or $file.Name -match '(?i)(^|[._-])(weights?|model|checkpoint|dataset|voice|evaluation|benchmark|credential|secret)([._-]|$)|\.(onnx|ort|safetensors|gguf|pt|pth|ckpt)$') {
        throw "Large, private, or optional artifact rejected: $($file.Name)"
    }
}
foreach ($file in $files) {
    $ext = [IO.Path]::GetExtension($file.Name)
    if ($file.Name -in @('.trex-rc-publish-owned', 'createdump.exe') -or $ext -in @('.pdb', '.lib')) { continue }
    $relative = [IO.Path]::GetRelativePath($publish, $file.FullName)
    $destination = Join-Path $outputPath $relative
    New-Item -ItemType Directory -Path ([IO.Directory]::GetParent($destination).FullName) -Force | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
}
foreach ($name in @('LICENSE', 'THIRD_PARTY_NOTICES.md', 'VERSION')) {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $outputPath
}
if ($CandidateVersion) { Set-Content -LiteralPath (Join-Path $outputPath 'VERSION') -Value $packageVersion -Encoding utf8 }
Copy-Item -LiteralPath (Join-Path $root 'docs/TREX-WORKSPACE-MCP.md') -Destination $outputPath
$runtimeConfiguration = Get-Content -LiteralPath (Join-Path $publish 'T-Rex.runtimeconfig.json') -Raw | ConvertFrom-Json
$runtimeVersion = @($runtimeConfiguration.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App')[0].version
if ([string]$runtimeVersion -notmatch '^10\.\d+\.\d+$') { throw 'Published .NET runtime version is unavailable; cannot select matching runtime notices.' }
$runtimePackage = Join-Path (Join-Path $userProfile '.nuget/packages/microsoft.netcore.app.runtime.win-x64') $runtimeVersion
foreach ($notice in @(@{ source = 'LICENSE.TXT'; target = 'DOTNET-LICENSE.TXT' }, @{ source = 'THIRD-PARTY-NOTICES.TXT'; target = 'DOTNET-THIRD-PARTY-NOTICES.TXT' })) {
    $source = Join-Path $runtimePackage $notice.source
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Matching .NET runtime notice missing: $source" }
    Copy-Item -LiteralPath $source -Destination (Join-Path $outputPath $notice.target)
}
$depsPath = Join-Path $publish 'T-Rex.deps.json'
if (-not (Test-Path -LiteralPath $depsPath -PathType Leaf)) { throw 'Published dependency manifest missing; cannot audit package notices.' }
$deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json
$targetKey = [string]$deps.runtimeTarget.name
$target = $deps.targets.PSObject.Properties[$targetKey].Value
if (-not $target) { throw "Published dependency target missing: $targetKey" }
$restoreAssets = Get-Content -LiteralPath (Join-Path $root 'src/Trex.Desktop/obj/project.assets.json') -Raw | ConvertFrom-Json
$nugetRoots = @($restoreAssets.packageFolders.PSObject.Properties.Name) + @((Join-Path $userProfile '.nuget/packages'), (Join-Path $root '.tmp/trex-terminal-packages'))
$licenseAudit = [Collections.Generic.List[string]]::new()
foreach ($library in ($deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' })) {
    $cachePath = $nugetRoots | ForEach-Object { Join-Path $_ ([string]$library.Value.path) } | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    $licenseFiles = if ($cachePath -and (Test-Path -LiteralPath $cachePath -PathType Container)) {
        @(Get-ChildItem -LiteralPath $cachePath -File -Recurse -Force | Where-Object { $_.Name -match '(?i)^(license|licence|notice|third[._ -]?party[._ -]?notices)([._-]|$)' })
    } else { @() }
    if (-not $licenseFiles.Count) {
        $licenseAudit.Add("$($library.Name): no package-local license/notice file found in NuGet cache; consult THIRD_PARTY_NOTICES.md.")
        continue
    }
    $packageNoticeDir = Join-Path (Join-Path $outputPath 'licenses') (([string]$library.Value.path) -replace '/', '-')
    New-Item -ItemType Directory -Path $packageNoticeDir -Force | Out-Null
    foreach ($licenseFile in $licenseFiles) {
        $relative = [IO.Path]::GetRelativePath($cachePath, $licenseFile.FullName)
        $noticeName = ($relative -replace '[\\/]', '-')
        Copy-Item -LiteralPath $licenseFile.FullName -Destination (Join-Path $packageNoticeDir $noticeName)
    }
}
if ($licenseAudit.Count) {
    @('Local NuGet license-file audit', 'The package carries available license and notice files under licenses/. These runtime package entries had no matching file in the local cache:') + $licenseAudit |
        Set-Content -LiteralPath (Join-Path $outputPath 'PACKAGE-LICENSE-AUDIT.txt') -Encoding utf8
}
foreach ($name in @('Trex-Install-RC.ps1', 'Trex-Uninstall-RC.ps1', 'Trex-Launch-RC.ps1', 'Trex-RC.Common.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $outputPath
}
@'
T-Rex Windows private review package

This is a portable desktop package. It does not register an OS installer,
modify registry or PATH, or create shortcuts. Run T-Rex.exe directly to use its
portable data folder. No SDK or PowerShell installation is needed for T-Rex.exe.
Optional lifecycle scripts require an existing script-permitting execution policy;
this package never changes that policy. Use Trex-Install-RC.ps1 with explicit InstallRoot and
ProfileRoot paths, then launch with Trex-Launch-RC.ps1. Keep
ProfileRoot outside the application payload. Upgrade replaces only a verified
T-Rex RC payload. Uninstall removes only that payload and preserves the profile.
The public T-Rex installation and updater remain separate.
'@ | Set-Content -LiteralPath (Join-Path $outputPath 'RC-README.txt') -Encoding utf8

$inventory = @(Get-ChildItem -LiteralPath $outputPath -File -Recurse -Force | Where-Object Name -ne 'trex-rc-manifest.json' | ForEach-Object {
    [ordered]@{
        path = [IO.Path]::GetRelativePath($outputPath, $_.FullName).Replace('\', '/')
        size = [long]$_.Length
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
$manifest = [ordered]@{
    product = 'T-Rex'; channel = 'private-review'; version = $packageVersion
    runtime = $Runtime; entrypoint = 'T-Rex.exe'; profile = 'sibling-data-folder'; updater = 'disabled-until-Trex-feed-configured'
    createdUtc = [DateTime]::UtcNow.ToString('o'); files = $inventory
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $outputPath 'trex-rc-manifest.json') -Encoding utf8
Get-RcManifest $outputPath | Out-Null
Write-Host "Staged portable package in $outputPath"
