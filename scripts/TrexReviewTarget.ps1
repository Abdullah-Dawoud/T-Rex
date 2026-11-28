# Read-only target validation for the isolated collaboration review. Never resolve by application name.
function Assert-TrexReviewOutputIdle {
    param([string]$OutputDirectory)
    $taskPrefix = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    foreach ($taskRunningReview in @(Get-Process -Name T-Rex -ErrorAction SilentlyContinue)) {
        try { $taskRunningPath = $taskRunningReview.MainModule.FileName }
        catch { throw 'A Trex/T-Rex process cannot be inspected. Rebuilding is blocked; no process was modified.' }
        if (-not $taskRunningPath) { throw 'A Trex/T-Rex process path is unknown. Rebuilding is blocked.' }
        if ([IO.Path]::GetFullPath($taskRunningPath).StartsWith($taskPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'This review output is running. Rebuilding is blocked; its owner must close it normally. No process was modified.'
        }
    }
}

function Assert-TrexReviewPath {
    param([string]$Path, [string]$Root)
    $target = [IO.Path]::GetFullPath($Path)
    $boundary = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Root))
    if (-not $target.StartsWith($boundary + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Review target is outside its isolated directory.'
    }
    $cursor = $target
    while ($cursor -and $cursor.Length -ge $boundary.Length) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Review target contains a link or reparse point; native targeting is blocked.'
            }
        }
        if ($cursor -eq $boundary) { break }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $target
}

function Get-TrexReviewEmbeddedProfile {
    param([string]$Assembly)
    # Inspect metadata without loading or executing application code or resolving its dependencies.
    $stream = [IO.File]::OpenRead($Assembly)
    $pe = $null
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($handle in $metadata.GetAssemblyDefinition().GetCustomAttributes()) {
            $attribute = $metadata.GetCustomAttribute($handle)
            if ($attribute.Constructor.Kind -ne 'MemberReference') { continue }
            $member = $metadata.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$attribute.Constructor)
            if ($member.Parent.Kind -ne 'TypeReference') { continue }
            $type = $metadata.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$member.Parent)
            if ($metadata.GetString($type.Namespace) -ne 'System.Reflection' -or $metadata.GetString($type.Name) -ne 'AssemblyMetadataAttribute') { continue }
            $blob = $metadata.GetBlobReader($attribute.Value)
            if ($blob.ReadUInt16() -ne 1) { throw 'Invalid review assembly metadata.' }
            $key = $blob.ReadSerializedString(); $value = $blob.ReadSerializedString()
            if ($key -eq 'TrexReviewProfile') { return $value }
        }
        throw 'Assembly has no embedded isolated review profile.'
    }
    finally { if ($pe) { $pe.Dispose() }; $stream.Dispose() }
}

function Resolve-TrexReviewTarget {
    param([string]$RepositoryRoot, [switch]$AfterBuild, [ValidateSet('Collaboration','Reliability','Panels','MediaTiming','ArtifactRepair','Universal','Production','Effortless','SetupRepair','Educational','MediaReliability','DispatchQuestions','Arabic','Recovery','ProductUX','Intelligent')][string]$ReviewName = 'Collaboration')
    $root = [IO.Path]::GetFullPath($RepositoryRoot)
    $buildFolder = if ($ReviewName -eq 'Panels') { '.tmp/trex-panels-build' } elseif ($ReviewName -eq 'Reliability') { '.tmp/trex-reliability-build' } else { '.tmp/trex-ownership-build' }
    $reviewFolder = if ($ReviewName -eq 'Panels') { '.tmp/trex-panels-review/home' } elseif ($ReviewName -eq 'Reliability') { '.tmp/trex-reliability-review/home' } else { '.tmp/trex-collaboration-review/home' }
    $manifestFile = if ($ReviewName -eq 'Panels') { '.tmp/trex-panels-build-manifest.json' } elseif ($ReviewName -eq 'Reliability') { '.tmp/trex-reliability-build-manifest.json' } else { '.tmp/trex-collaboration-build-manifest.json' }
    if ($ReviewName -eq 'MediaTiming') {
        $buildFolder = '.tmp/trex-media-timing-build'
        $reviewFolder = '.tmp/trex-media-timing-review/home'
        $manifestFile = '.tmp/trex-media-timing-build-manifest.json'
    }
    if ($ReviewName -eq 'ArtifactRepair') {
        $buildFolder = '.tmp/trex-artifact-repair-build'
        $reviewFolder = '.tmp/trex-artifact-repair-review/home'
        $manifestFile = '.tmp/trex-artifact-repair-build-manifest.json'
    }
    if ($ReviewName -eq 'Universal') {
        $buildFolder = '.tmp/trex-universal-build'
        $reviewFolder = '.tmp/trex-universal-review/home'
        $manifestFile = '.tmp/trex-universal-build-manifest.json'
    }
    if ($ReviewName -eq 'Production') {
        $buildFolder = '.tmp/trex-production-build'
        $reviewFolder = '.tmp/trex-production-review/home'
        $manifestFile = '.tmp/trex-production-build-manifest.json'
    }
    if ($ReviewName -eq 'Effortless') {
        $buildFolder = '.tmp/trex-effortless-build'
        $reviewFolder = '.tmp/trex-effortless-review/home'
        $manifestFile = '.tmp/trex-effortless-build-manifest.json'
    }
    if ($ReviewName -eq 'SetupRepair') {
        $buildFolder = '.tmp/trex-effortless-repair-build'
        $reviewFolder = '.tmp/trex-effortless-review/repair-home'
        $manifestFile = '.tmp/trex-effortless-repair-build-manifest.json'
    }
    if ($ReviewName -eq 'Educational') {
        $buildFolder = '.tmp/trex-educational-build'
        $reviewFolder = '.tmp/trex-educational-review/home'
        $manifestFile = '.tmp/trex-educational-build-manifest.json'
    }
    if ($ReviewName -eq 'MediaReliability') {
        $buildFolder = '.tmp/trex-media-reliability-build'
        $reviewFolder = '.tmp/trex-media-reliability-review/home'
        $manifestFile = '.tmp/trex-media-reliability-build-manifest.json'
    }
    if ($ReviewName -eq 'DispatchQuestions') {
        $buildFolder = '.tmp/trex-dispatch-questions-build'
        $reviewFolder = '.tmp/trex-dispatch-questions-review/home'
        $manifestFile = '.tmp/trex-dispatch-questions-build-manifest.json'
    }
    if ($ReviewName -eq 'Recovery') {
        $buildFolder = '.tmp/trex-recovery-build'
        $reviewFolder = '.tmp/trex-recovery-review/home'
        $manifestFile = '.tmp/trex-recovery-build-manifest.json'
    }
    if ($ReviewName -eq 'Arabic') {
        $buildFolder = '.tmp/trex-arabic-build'
        $reviewFolder = '.tmp/trex-arabic-review/home'
        $manifestFile = '.tmp/trex-arabic-build-manifest.json'
    }
    if ($ReviewName -eq 'ProductUX') {
        $buildFolder = '.tmp/trex-reliability-build'
        $reviewFolder = '.tmp/trex-product-ux-review/home'
        $manifestFile = '.tmp/trex-product-ux-build-manifest.json'
    }
    if ($ReviewName -eq 'Intelligent') {
        $buildFolder = '.tmp/trex-panels-build'
        $reviewFolder = '.tmp/trex-intelligent-review/home'
        $manifestFile = '.tmp/trex-intelligent-build-manifest.json'
    }
    $build = Assert-TrexReviewPath (Join-Path $root $buildFolder) $root
    $reviewProfile = Assert-TrexReviewPath (Join-Path $root $reviewFolder) $root
    $executable = Assert-TrexReviewPath (Join-Path $build 'Trex.Desktop/Debug/net10.0/T-Rex.exe') $root
    $assembly = Assert-TrexReviewPath (Join-Path $build 'Trex.Desktop/Debug/net10.0/T-Rex.dll') $root
    $manifestPath = Assert-TrexReviewPath (Join-Path $root $manifestFile) $root
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf) -or -not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
        throw 'Isolated review executable or assembly is missing. No installed-application fallback is allowed.'
    }
    $embedded = Get-TrexReviewEmbeddedProfile $assembly
    if ([IO.Path]::GetFullPath($embedded) -ne $reviewProfile) { throw 'Embedded profile does not match the isolated review profile.' }
    $exeHash = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
    $assemblyHash = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash
    if ($AfterBuild) {
        [ordered]@{ date = (Get-Date -Format 'yyyy-MM-dd'); assembly = $assembly; assembly_sha256 = $assemblyHash;
            executable_sha256 = $exeHash; profile = $reviewProfile; configuration = 'Debug net10.0; isolated review profile embedded';
            native_pointer_keyboard = 'Unverified; native helper launch is blocked'; paid_provider_tasks = 0 } |
            ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding utf8
    }
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'Review manifest is missing. Rebuild explicitly; native targeting is blocked.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if (-not $manifest.assembly -or -not $manifest.profile -or [IO.Path]::GetFullPath($manifest.assembly) -ne $assembly -or [IO.Path]::GetFullPath($manifest.profile) -ne $reviewProfile) {
        throw 'Review manifest resolves to a different executable directory or profile.'
    }
    if ($manifest.executable_sha256 -ne $exeHash -or $manifest.assembly_sha256 -ne $assemblyHash) { throw 'Review binary hash mismatch. Rebuild explicitly; launch is blocked.' }
    return [pscustomobject]@{ executable = $executable; assembly = $assembly; profile = $reviewProfile; executable_sha256 = $exeHash;
        assembly_sha256 = $assemblyHash; launch_method = 'Exact absolute executable; UseShellExecute=false; child-only profile environment';
        native_automation_allowed = $false; native_blocker = 'The desktop helper remapped an explicit path to installed T-Rex. Never use helper launch or application-name recovery.' }
}

function New-TrexReviewStartInfo {
    param($Target, [string]$RepositoryRoot, [string]$SdkRoot, [switch]$SoftwareRendering)
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Target.executable
    $start.WorkingDirectory = $RepositoryRoot
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    # This launcher opens an interactive review, not a background helper.
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Normal
    foreach ($name in @('TREX_HOME','TIREX_HOME','TREX_HOME')) { $start.Environment[$name] = $Target.profile }
    $start.Environment['DOTNET_ROOT'] = $SdkRoot
    if ($SoftwareRendering) { $start.ArgumentList.Add('--software-rendering') }
    return $start
}





