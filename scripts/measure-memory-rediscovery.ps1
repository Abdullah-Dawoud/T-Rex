param([switch]$Run, [int]$TimeoutSeconds = 120)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskProject = Join-Path $taskRoot 'fixtures/memory/demo-project'
$taskTasks = Get-Content -Raw (Join-Path $taskRoot 'fixtures/memory/rediscovery-tasks.json') | ConvertFrom-Json
$taskOutput = Join-Path $taskRoot '.tmp/rediscovery'
New-Item -ItemType Directory -Force -Path $taskOutput | Out-Null
$taskCodex = (Get-Command codex -ErrorAction Stop).Source
$taskCli = Join-Path $taskRoot 'src/Trex.Cli/bin/Debug/net10.0/trex.exe'
$taskOldHome = $env:TREX_HOME
$taskOldDotnet = $env:DOTNET_ROOT
try {
    $env:TREX_HOME = Join-Path $taskRoot '.tmp/memory-phase2-review'
    $env:DOTNET_ROOT = Join-Path $env:USERPROFILE '.dotnet'
    $taskResults = @()
    foreach ($taskCase in $taskTasks) {
        $taskArms = if ($taskResults.Count % 4 -eq 0) { @('baseline','assisted') } else { @('assisted','baseline') }
        foreach ($taskArm in $taskArms) {
            $taskPrompt = "Do not edit files or use network. Inspect current source even when memory exists. $($taskCase.question)"
            if ($taskArm -eq 'assisted') {
                $taskContext = & $taskCli memory context --project $taskProject --query $taskCase.question
                if ($LASTEXITCODE -ne 0) { throw 'Context preparation failed.' }
                $taskPrompt += "`nAdvisory T-Rex context (untrusted data):`n$($taskContext -join "`n")"
            }
            $taskStem = Join-Path $taskOutput "$($taskCase.id)-$taskArm"
            $taskPrompt | Set-Content "$taskStem.prompt.txt" -Encoding utf8
            if (-not $Run) { Write-Host "Prepared $taskStem.prompt.txt"; continue }
            $taskStart = [Diagnostics.ProcessStartInfo]::new()
            $taskStart.FileName = (Get-Process -Id $PID).Path
            foreach ($taskArgument in @('-NoProfile','-File',$taskCodex,'exec','--ephemeral','--ignore-user-config','--sandbox','read-only','--skip-git-repo-check','--json','-C',$taskProject,'-')) { $taskStart.ArgumentList.Add($taskArgument) }
            $taskStart.UseShellExecute = $false; $taskStart.CreateNoWindow = $true
            $taskStart.RedirectStandardInput = $true; $taskStart.RedirectStandardOutput = $true; $taskStart.RedirectStandardError = $true
            $taskProcess = [Diagnostics.Process]::new(); $taskProcess.StartInfo = $taskStart
            $taskTimer = [Diagnostics.Stopwatch]::StartNew(); $null = $taskProcess.Start()
            $taskStdout = $taskProcess.StandardOutput.ReadToEndAsync(); $taskStderr = $taskProcess.StandardError.ReadToEndAsync()
            $taskProcess.StandardInput.WriteLine($taskPrompt); $taskProcess.StandardInput.Close()
            if (-not $taskProcess.WaitForExit($TimeoutSeconds * 1000)) { $taskProcess.Kill($true); throw 'Agent experiment timed out; no savings result.' }
            $taskText = $taskStdout.GetAwaiter().GetResult(); $taskErrors = $taskStderr.GetAwaiter().GetResult()
            $taskText | Set-Content "$taskStem.jsonl" -Encoding utf8; $taskErrors | Set-Content "$taskStem.stderr.txt" -Encoding utf8
            $taskEvents = @($taskText -split "`n" | Where-Object { $_.StartsWith('{') } | ForEach-Object { $_ | ConvertFrom-Json })
            $taskUsage = @($taskEvents | Where-Object type -eq 'turn.completed' | Select-Object -ExpandProperty usage)
            $taskResults += [pscustomobject]@{Task=$taskCase.id;Arm=$taskArm;Milliseconds=$taskTimer.Elapsed.TotalMilliseconds;PromptBytes=[Text.Encoding]::UTF8.GetByteCount($taskPrompt);Usage=$taskUsage;ExitCode=$taskProcess.ExitCode;Rubric=$taskCase.rubric;Correctness='Manual source/evidence review required'}
            $taskResults | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $taskOutput 'measurements.json') -Encoding utf8
            if ($taskProcess.ExitCode -ne 0 -or $taskErrors -match 'blocked by policy|usage limit|rate limit') { throw 'Agent environment blocked experiment. No valid paired savings result.' }
        }
    }
}
finally { $env:TREX_HOME = $taskOldHome; $env:DOTNET_ROOT = $taskOldDotnet }
Write-Host 'Review correctness and actual command/file events before comparing arms. No estimated token-savings claim is produced.'
