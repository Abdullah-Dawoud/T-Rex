param(
    [switch]$DryRun,
    [switch]$Cleanup,
    [switch]$HashDuplicates,
    [string]$Manifest,
    [string]$ApprovedManifestSha256,
    [ValidateRange(2,10)][int]$KeepBuilds = 2,
    [string]$ReportPrefix = 'trex-storage'
)
$ErrorActionPreference = 'Stop'
if ($DryRun -and $Cleanup) { throw 'DryRun and Cleanup are mutually exclusive.' }
if ($ReportPrefix -notmatch '^[a-zA-Z0-9-]+$') { throw 'ReportPrefix must be a simple report name.' }
if ($Cleanup -and (-not $Manifest -or $ApprovedManifestSha256 -notmatch '^[a-fA-F0-9]{64}$')) {
    throw 'Cleanup requires the reviewed Manifest and its explicitly approved SHA-256. The default mode is a dry run.'
}
if ($Cleanup -and ((Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash -ne $ApprovedManifestSha256)) {
    throw 'The deletion manifest does not match the explicitly approved hash. Nothing was deleted.'
}
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskPython = Join-Path $env:USERPROFILE '.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe'
if (-not (Test-Path -LiteralPath $taskPython -PathType Leaf)) { throw 'The existing bundled Python runtime is unavailable. Nothing was installed or deleted.' }
$taskTemporaryRoot = [IO.Path]::GetFullPath((Join-Path $taskRoot '.tmp'))
$taskProcessPath = Join-Path $taskRoot ('reports/' + $ReportPrefix + '-processes.json')
$taskCursor = [IO.Path]::GetDirectoryName($taskProcessPath)
while ($taskCursor) {
    if ((Test-Path -LiteralPath $taskCursor) -and ((Get-Item -LiteralPath $taskCursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Report output contains a reparse point; nothing was changed.' }
    $taskParent = [IO.Path]::GetDirectoryName($taskCursor)
    if ($taskParent -eq $taskCursor) { break }; $taskCursor = $taskParent
}
$taskProcessComplete = $true
try {
    $taskAllProcesses = @(Get-CimInstance Win32_Process -ErrorAction Stop)
    $taskTemporaryDirectories = @(Get-ChildItem -LiteralPath $taskTemporaryRoot -Directory -Force | Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) })
    $taskProcessRows = @($taskAllProcesses | ForEach-Object {
        $taskProcess = $_
        $taskReferences = @()
        $taskNormalizedCommand = if ($taskProcess.CommandLine) { $taskProcess.CommandLine.Replace('/', '\') } else { '' }
        foreach ($taskDirectory in $taskTemporaryDirectories) {
            if (($taskProcess.ExecutablePath -and $taskProcess.ExecutablePath.StartsWith($taskDirectory.FullName + '\', [StringComparison]::OrdinalIgnoreCase)) -or
                ($taskNormalizedCommand.IndexOf($taskDirectory.FullName, [StringComparison]::OrdinalIgnoreCase) -ge 0)) {
                $taskReferences += $taskDirectory.Name
            }
        }
        if ($taskReferences.Count -or $taskProcess.ProcessId -eq 41016 -or $taskProcess.Name -match 'T-Rex|dotnet|testhost|MSBuild') {
            $taskModules = @()
            if ($taskProcess.Name -match 'T-Rex|dotnet|testhost|MSBuild') {
                try {
                    $taskModules = @((Get-Process -Id $taskProcess.ProcessId -ErrorAction Stop).Modules | Where-Object { $_.FileName.StartsWith($taskTemporaryRoot + '\', [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object {
                        $taskRelative = $_.FileName.Substring($taskTemporaryRoot.Length + 1)
                        $taskReferences += $taskRelative.Split('\')[0]
                        $_.FileName
                    })
                } catch { throw 'Loaded module inspection failed; process usage is uncertain.' }
            }
            [ordered]@{pid=$taskProcess.ProcessId;name=$taskProcess.Name;executable=$taskProcess.ExecutablePath;temporary_roots=@($taskReferences | Select-Object -Unique);modules=$taskModules}
        }
    })
} catch {
    $taskProcessComplete = $false; $taskProcessRows = @()
    if ($Cleanup) { throw 'Process inspection is unavailable. Cleanup is blocked; no deletion occurred.' }
}
[ordered]@{observed_utc=[DateTime]::UtcNow.ToString('o');complete=$taskProcessComplete;processes=$taskProcessRows} |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $taskProcessPath -Encoding utf8
$taskArguments = @((Join-Path $PSScriptRoot 'trex_storage.py'), $(if ($Cleanup) {'apply'} else {'audit'}),
    '--root', $taskTemporaryRoot, '--processes', $taskProcessPath)
if ($Cleanup) {
    $taskArguments += @('--manifest', [IO.Path]::GetFullPath($Manifest), '--approved-manifest-sha256', $ApprovedManifestSha256,
        '--output', (Join-Path $taskRoot ('reports/' + $ReportPrefix + '-cleanup.json')))
} else {
    $taskArguments += @('--output', (Join-Path $taskRoot ('reports/' + $ReportPrefix + '-inventory.json')), '--keep-builds', $KeepBuilds)
    if ($HashDuplicates) { $taskArguments += '--hash-duplicates' }
}
& $taskPython @taskArguments
if ($LASTEXITCODE -ne 0) { throw 'Storage operation failed closed. Inspect the report; no fallback deletion is allowed.' }
