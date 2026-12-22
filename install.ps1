# T-Rex, in one line (Windows PowerShell):
#
#   irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-Rex/main/install.ps1 | iex
#
# It downloads install/trex-install.ps1 and runs it in a PowerShell of its own, so this window's settings and session stay as they are.
# That script installs the newest release for you only (no administrator rights) after checking its signature and checksum.
& {
    $ErrorActionPreference = 'Stop'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $script = Join-Path ([IO.Path]::GetTempPath()) ('trex-install-' + [Guid]::NewGuid().ToString('N') + '.ps1')
    try {
        Invoke-WebRequest 'https://raw.githubusercontent.com/Abdullah-Dawoud/T-Rex/main/install/trex-install.ps1' -OutFile $script -UseBasicParsing
        & (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -ExecutionPolicy Bypass -File $script
    }
    finally { Remove-Item -LiteralPath $script -Force -ErrorAction SilentlyContinue }
}
