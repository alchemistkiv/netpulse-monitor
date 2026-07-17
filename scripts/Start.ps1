$ErrorActionPreference = 'Stop'
$appPath = Join-Path $PSScriptRoot 'NetPulse-Monitor.exe'

try {
    Invoke-WebRequest 'http://127.0.0.1:5137/api/health' -UseBasicParsing -TimeoutSec 1 | Out-Null
}
catch {
    if (-not (Test-Path -LiteralPath $appPath)) { throw "Application not found: $appPath" }
    Start-Process -FilePath $appPath -WorkingDirectory $PSScriptRoot -WindowStyle Hidden
    $deadline = (Get-Date).AddSeconds(20)
    do {
        try {
            Invoke-WebRequest 'http://127.0.0.1:5137/api/health' -UseBasicParsing -TimeoutSec 1 | Out-Null
            break
        }
        catch { Start-Sleep -Milliseconds 400 }
    } while ((Get-Date) -lt $deadline)
}

Start-Process 'http://127.0.0.1:5137/'
