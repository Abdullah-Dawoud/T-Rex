[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Executable,
    [string]$PreviewFile,
    [ValidateRange(5, 180)][int]$TimeoutSeconds = 45
)

$ErrorActionPreference = 'Stop'
$app = Get-Item -LiteralPath $Executable
if ($app.PSIsContainer) { throw 'Provide the packaged desktop executable.' }
$profile = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("trex-desktop-smoke-" + [Guid]::NewGuid().ToString('N')))
$start = [Diagnostics.ProcessStartInfo]::new($app.FullName)
$start.WorkingDirectory = $app.DirectoryName
$start.UseShellExecute = $false
$start.ArgumentList.Add('--startup-smoke-test')
$start.Environment['TREX_HOME'] = $profile.FullName
$start.Environment['TREX_PORTABLE_HOME'] = $profile.FullName
if ($PreviewFile) {
    $fixture = Get-Item -LiteralPath $PreviewFile
    if ($fixture.PSIsContainer) { throw 'Provide a single preview fixture file.' }
    # Text fixtures must contain TREX_RENDER_PROBE so the app can verify body content.
    $copy = Join-Path $profile.FullName $fixture.Name
    Copy-Item -LiteralPath $fixture.FullName -Destination $copy
    '{"schema_version":8,"first_run_complete":true,"workspace_panel_open":false}' |
        Set-Content -LiteralPath (Join-Path $profile.FullName 'settings.json') -Encoding utf8
    $start.Environment['TREX_SMOKE_PREVIEW'] = $copy
    $start.Environment['TREX_VERIFY_MEDIA_PLAYBACK'] = '1'
    [void]$start.Environment.Remove('TREX_VERIFY_MEDIA_PLAYBACK_EXIT')
}
$clock = [Diagnostics.Stopwatch]::StartNew()
$process = [Diagnostics.Process]::Start($start)
try {
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) { throw 'Desktop startup smoke test did not exit within its test budget.' }
    $log = Join-Path $profile.FullName 'logs/desktop-lifecycle.jsonl'
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $log -PathType Leaf)) {
        throw "Desktop exit code $($process.ExitCode) or missing lifecycle log. Profile: $($profile.FullName)"
    }
    $events = @(Get-Content -LiteralPath $log | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object pid -eq $process.Id)
    if (-not ($events | Where-Object { $_.state -eq 'smoke_window_visible' -and $_.detail -eq 'true' }) -or
        -not ($events | Where-Object state -eq 'desktop_exit') -or ($events | Where-Object state -eq 'startup_failed')) {
        throw "Missing proof of a visible window and clean shutdown. Profile: $($profile.FullName)"
    }
    if ($PreviewFile -and -not ($events | Where-Object { $_.state -eq 'smoke_preview' -and $_.detail -like '*rendered=True' })) {
        throw "Preview did not render or decode. Evidence: $log"
    }
    [pscustomobject]@{
        executable = $app.Name
        process = $process.Id
        visibleWindow = $true
        exitCode = $process.ExitCode
        elapsedMilliseconds = $clock.ElapsedMilliseconds
        preview = @($events | Where-Object state -eq 'smoke_preview' | Select-Object -ExpandProperty detail)
        evidence = $log
    } | ConvertTo-Json -Compress
}
finally {
    if (-not $process.HasExited) {
        $process.Kill($true)
        [void]$process.WaitForExit(5000)
    }
    $process.Dispose()
}
