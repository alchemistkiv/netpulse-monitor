param([switch]$DeleteData, [switch]$Detached)

$ErrorActionPreference = 'Stop'
$taskName = 'NetPulse Monitor'
$programsRoot = Join-Path $env:LOCALAPPDATA 'Programs'
$installDir = Join-Path $programsRoot 'NetPulseMonitor'
$appPath = Join-Path $installDir 'NetPulse-Monitor.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'NetPulseMonitor'

$root = [IO.Path]::GetFullPath($programsRoot).TrimEnd('\') + '\'
$installFull = [IO.Path]::GetFullPath($installDir).TrimEnd('\') + '\'
if (-not $installFull.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Unsafe installation path: $installDir"
}

$scriptRootFull = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
if (-not $Detached -and $scriptRootFull.Equals($installFull.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
    $tempScript = Join-Path $env:TEMP ("NetPulse-Uninstall-" + [guid]::NewGuid().ToString('N') + '.ps1')
    Copy-Item -LiteralPath $PSCommandPath -Destination $tempScript -Force
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$tempScript`"", '-Detached')
    if ($DeleteData) { $arguments += '-DeleteData' }
    Start-Process powershell.exe -ArgumentList $arguments -WindowStyle Hidden
    Write-Host 'NetPulse Monitor uninstall is continuing in the background.' -ForegroundColor Yellow
    exit 0
}

if ($Detached) { Start-Sleep -Seconds 2 }

if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

Get-CimInstance Win32_Process -Filter "Name = 'NetPulse-Monitor.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.ExecutablePath -eq $appPath } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

$shortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\NetPulse Monitor.lnk'
Remove-Item -LiteralPath $shortcut -Force -ErrorAction SilentlyContinue
for ($attempt = 1; $attempt -le 30; $attempt++) {
    Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
    if (-not (Test-Path -LiteralPath $installDir)) { break }
    Start-Sleep -Milliseconds 500
}

if ($DeleteData) {
    Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $Detached) {
    if ($DeleteData) {
        Write-Host 'NetPulse Monitor and its historical data were removed.' -ForegroundColor Yellow
    } else {
        Write-Host 'NetPulse Monitor was removed. Historical data was preserved.' -ForegroundColor Yellow
        Write-Host "Data location: $dataDir"
    }
}

if ($Detached) { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue }
