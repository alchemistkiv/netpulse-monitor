param([switch]$NoOpen)

$ErrorActionPreference = 'Stop'
$taskName = 'NetPulse Monitor'
$programsRoot = Join-Path $env:LOCALAPPDATA 'Programs'
$installDir = Join-Path $programsRoot 'NetPulseMonitor'
$backupDir = Join-Path $programsRoot 'NetPulseMonitor.backup'
$stageDir = Join-Path $programsRoot ("NetPulseMonitor.update-" + [guid]::NewGuid().ToString('N'))
$appPath = Join-Path $installDir 'NetPulse-Monitor.exe'
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\NetPulse Monitor.lnk'

function Assert-SafeProgramPath([string]$Path) {
    $root = [IO.Path]::GetFullPath($programsRoot).TrimEnd('\') + '\'
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\') + '\'
    if (-not $full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Unsafe installation path: $Path"
    }
}

function Wait-ForInstalledProcessExit {
    $deadline = (Get-Date).AddSeconds(8)
    do {
        $running = Get-CimInstance Win32_Process -Filter "Name = 'NetPulse-Monitor.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.ExecutablePath -eq $appPath }
        if (-not $running) { return }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw 'The previous NetPulse Monitor process did not exit in time.'
}

function Move-DirectoryWithRetry([string]$Source, [string]$Destination) {
    $lastError = $null
    for ($attempt = 1; $attempt -le 12; $attempt++) {
        try {
            Move-Item -LiteralPath $Source -Destination $Destination -ErrorAction Stop
            return
        } catch {
            $lastError = $_
            Start-Sleep -Milliseconds 300
        }
    }
    throw $lastError
}

Assert-SafeProgramPath $installDir
Assert-SafeProgramPath $backupDir
Assert-SafeProgramPath $stageDir

$sourceExe = Join-Path $PSScriptRoot 'NetPulse-Monitor.exe'
if (-not (Test-Path -LiteralPath $sourceExe)) {
    throw "NetPulse-Monitor.exe was not found next to INSTALL.cmd. Extract the complete release zip before installing."
}

$sourceFull = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
$targetFull = [IO.Path]::GetFullPath($installDir).TrimEnd('\')
if ($sourceFull.Equals($targetFull, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Install updates from a freshly extracted GitHub release, not from the active installation directory.'
}

# Stage and validate the complete update before stopping the running version.
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
try {
    Copy-Item -Path (Join-Path $PSScriptRoot '*') -Destination $stageDir -Recurse -Force
    foreach ($required in @('NetPulse-Monitor.exe', 'wwwroot\index.html', 'Install.ps1', 'Uninstall.ps1', 'OPEN_DASHBOARD.cmd')) {
        if (-not (Test-Path -LiteralPath (Join-Path $stageDir $required))) {
            throw "Staged package validation failed; missing $required"
        }
    }
} catch {
    Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    throw
}

$hadInstall = Test-Path -LiteralPath $installDir
$swapped = $false
try {
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name = 'NetPulse-Monitor.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ExecutablePath -eq $appPath } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Wait-ForInstalledProcessExit

    Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    if ($hadInstall) { Move-DirectoryWithRetry $installDir $backupDir }
    Move-DirectoryWithRetry $stageDir $installDir
    $swapped = $true

    $action = New-ScheduledTaskAction -Execute $appPath -WorkingDirectory $installDir
    $logonTrigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
    $watchdogTrigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) `
        -RepetitionInterval (New-TimeSpan -Minutes 5)
    $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -RestartCount 99 -RestartInterval (New-TimeSpan -Minutes 1)

    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger @($logonTrigger, $watchdogTrigger) `
        -Principal $principal -Settings $settings `
        -Description 'Lightweight internet outage monitoring, uptime tracking, and network diagnostics.' -Force | Out-Null

    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($startMenu)
    $shortcut.TargetPath = Join-Path $installDir 'OPEN_DASHBOARD.cmd'
    $shortcut.WorkingDirectory = $installDir
    $shortcut.Description = 'Open the NetPulse Monitor dashboard'
    $shortcut.Save()

    Start-ScheduledTask -TaskName $taskName
    $deadline = (Get-Date).AddSeconds(20)
    do {
        try {
            Invoke-WebRequest 'http://127.0.0.1:5137/api/health' -UseBasicParsing -TimeoutSec 1 | Out-Null
            Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
            if (-not $NoOpen) { Start-Process 'http://127.0.0.1:5137/' }
            Write-Host 'NetPulse Monitor is installed and running.' -ForegroundColor Green
            Write-Host "Install location: $installDir"
            exit 0
        } catch { Start-Sleep -Milliseconds 500 }
    } while ((Get-Date) -lt $deadline)

    throw 'NetPulse Monitor did not become healthy within 20 seconds.'
} catch {
    $failure = $_
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name = 'NetPulse-Monitor.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ExecutablePath -eq $appPath } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    try { Wait-ForInstalledProcessExit } catch { }
    if ($swapped) { Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $backupDir) {
        Move-DirectoryWithRetry $backupDir $installDir
        for ($attempt = 1; $attempt -le 10; $attempt++) {
            Start-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 500
            $restored = Get-CimInstance Win32_Process -Filter "Name = 'NetPulse-Monitor.exe'" -ErrorAction SilentlyContinue |
                Where-Object { $_.ExecutablePath -eq $appPath }
            if ($restored) { break }
        }
    } elseif (-not $hadInstall) {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $startMenu -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    throw "Installation failed and the previous version was restored. $($failure.Exception.Message)"
}
