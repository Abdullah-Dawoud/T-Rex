param([switch]$IncludeModels)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskOutput = Join-Path $taskRoot '.tmp/trex-intelligence-memory'
$taskDotnet = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskDotnet)) { $taskDotnet = (Get-Command dotnet -ErrorAction Stop).Source }
$taskPreviousReport = $env:TREX_MEMORY_BENCH_REPORT
try {
    $env:TREX_MEMORY_BENCH_REPORT = Join-Path $taskOutput 'reproduced.json'
    & $taskDotnet test (Join-Path $taskRoot 'tests/Trex.Tests') --no-restore "-p:TirexReviewArtifacts=$taskOutput/build" --filter 'FullyQualifiedName~TrexMemoryQualityTests' --logger 'console;verbosity=minimal'
    if ($LASTEXITCODE -ne 0) { throw 'Memory quality tests failed.' }
    Get-Content -LiteralPath $env:TREX_MEMORY_BENCH_REPORT
    if ($IncludeModels) {
        foreach ($taskModel in @('e5','minilm')) {
            $taskBundle = Join-Path $taskRoot ".tmp/model-evaluation/$taskModel"
            if (-not (Test-Path -LiteralPath (Join-Path $taskBundle 'embedding.json'))) { throw "Existing authorized model bundle missing: $taskBundle. No download was attempted." }
            & $taskDotnet run --project (Join-Path $taskRoot 'tools/Trex.MemoryBench') --no-restore "-p:TirexReviewArtifacts=$taskOutput/model-build" -- --bundle $taskBundle --corpus (Join-Path $taskRoot 'fixtures/memory/multilingual-evaluation.json') --output (Join-Path $taskOutput "$taskModel-reproduced.json")
            if ($LASTEXITCODE -ne 0) { throw "Local model benchmark failed: $taskModel" }
        }
    }
}
finally { $env:TREX_MEMORY_BENCH_REPORT = $taskPreviousReport }
