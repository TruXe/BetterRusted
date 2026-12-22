<#
.SYNOPSIS
    BetterRusted automatic server updater for Windows.

.DESCRIPTION
    Checks Steam for a new RustDedicated build (app 258550) and, when there is one:
      1. announces it in game for -NoticeMinutes (the BetterUpdate plugin shows a countdown banner; without it, chat only),
      2. saves and stops the server over RCON,
      3. runs install.ps1, which updates the game through SteamCMD and rebuilds/deploys BetterRusted against it,
      4. starts the server again with its start script.
    Also starts MySQL first when -MySqlStart is given and nothing listens on -MySqlPort.

    -Wipe map|full is used by the admin panel's wipe scheduler: the server announces the wipe, saves, starts this script and
    quits. The script waits for the server to exit, moves the map/save files (map) or also the blueprints (full) into
    <BackupDir>\wipe-<time> (nothing is deleted), sets +server.seed in the start script (-Seed keep|random|<number>) and
    starts the server again.

    Run it every 15 minutes: .\updater.ps1 -Install ... registers a Windows scheduled task that does that.
    Only one updater runs at a time (lock file). Everything is logged to <ServerDir>\betterrusted\logs\updater.log.

.EXAMPLE
    .\installer\updater.ps1 -ServerDir A:\RustServer\server -CheckOnly

.EXAMPLE
    .\installer\updater.ps1 -ServerDir A:\RustServer\server -MySqlStart A:\RustServer\start-mysql.bat -Install
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ServerDir,
    [string]$SteamCmdDir = 'C:\steamcmd',
    [string]$Branch = 'public',
    [int]$NoticeMinutes = 10,
    [string]$StartScript = '',
    [string]$MySqlStart = '',
    [int]$MySqlPort = 3306,
    [string]$Source = '',
    [int]$IntervalMinutes = 15,
    [switch]$CheckOnly,
    [switch]$Force,
    [switch]$Install,
    [switch]$Uninstall,
    [ValidateSet('', 'map', 'full')][string]$Wipe = '',
    [string]$Seed = 'keep',
    [string]$BackupDir = ''
)

Set-StrictMode -Version 3
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$RustAppId = 258550
if (-not $Source) { $Source = Split-Path -Parent $PSScriptRoot }
$ServerDir = (Resolve-Path -LiteralPath $ServerDir).ProviderPath
if (-not $StartScript) { $StartScript = Join-Path $ServerDir 'start-server.bat' }
$ServerExe = Join-Path $ServerDir 'RustDedicated.exe'
$LogDir = Join-Path $ServerDir 'betterrusted\logs'
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$LogFile = Join-Path $LogDir 'updater.log'
$TaskName = 'BetterRusted Updater (' + ($ServerDir -replace '[\\/:]', '_') + ')'

function Write-Log([string]$Message) {
    $line = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $Message
    Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8
    Write-Host $line
}

# ------------------------------------------------------------------ scheduled task

if ($Install -or $Uninstall) {
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    if ($Uninstall) { Write-Log "Scheduled task '$TaskName' removed"; exit 0 }
    $taskArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "`"$PSCommandPath`"", '-ServerDir', "`"$ServerDir`"",
        '-SteamCmdDir', "`"$SteamCmdDir`"", '-Branch', $Branch, '-NoticeMinutes', $NoticeMinutes, '-Source', "`"$Source`"")
    if ($MySqlStart) { $taskArgs += @('-MySqlStart', "`"$MySqlStart`"", '-MySqlPort', $MySqlPort) }
    if ($PSBoundParameters.ContainsKey('StartScript')) { $taskArgs += @('-StartScript', "`"$StartScript`"") }
    # Register-ScheduledTask has no 261-character limit on the command line (schtasks /TR has).
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ($taskArgs -join ' ') -WorkingDirectory $ServerDir
    $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
    $settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 2) `
        -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings `
        -Description 'Checks Steam for RustDedicated updates and applies them with an in-game countdown (BetterRusted).' | Out-Null
    Write-Log "Scheduled task '$TaskName' runs every $IntervalMinutes minutes"
    exit 0
}

# ------------------------------------------------------------------ single instance

$LockFile = Join-Path $ServerDir 'updater.lock'
# A wipe waits up to 10 minutes for a running update check; a regular run just skips.
for ($i = 0; $i -lt 120 -and (Test-Path -LiteralPath $LockFile); $i++) {
    $owner = 0
    [int]::TryParse((Get-Content -LiteralPath $LockFile -Raw).Trim(), [ref]$owner) | Out-Null
    if (-not ($owner -gt 0 -and (Get-Process -Id $owner -ErrorAction SilentlyContinue))) { break }
    if (-not $Wipe) { exit 0 }
    Start-Sleep 5
}
Set-Content -LiteralPath $LockFile -Value $PID -Encoding ASCII

# ------------------------------------------------------------------ helpers

function Get-InstalledBuild {
    $acf = Join-Path $ServerDir "steamapps\appmanifest_$RustAppId.acf"
    if (-not (Test-Path -LiteralPath $acf)) { return '' }
    $m = [regex]::Match((Get-Content -LiteralPath $acf -Raw), '"buildid"\s+"(\d+)"')
    if ($m.Success) { return $m.Groups[1].Value } else { return '' }
}

function Get-LatestBuild {
    $exe = Join-Path $SteamCmdDir 'steamcmd.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "steamcmd.exe not found in $SteamCmdDir" }
    # SteamCMD caches app info; drop the cache so the answer is current.
    Remove-Item -LiteralPath (Join-Path $SteamCmdDir 'appcache\appinfo.vdf') -Force -ErrorAction SilentlyContinue
    $out = & $exe +login anonymous +app_info_update 1 +app_info_print $RustAppId +quit 2>&1 | Out-String
    $m = [regex]::Match($out, '"branches"\s*\{.*?"' + [regex]::Escape($Branch) + '"\s*\{[^{}]*?"buildid"\s+"(\d+)"', 'Singleline')
    if (-not $m.Success) { throw "SteamCMD did not report a build for branch '$Branch'" }
    return $m.Groups[1].Value
}

function Get-ServerProcess {
    Get-Process -Name RustDedicated -ErrorAction SilentlyContinue | Where-Object { $_.Path -and ($_.Path -ieq $ServerExe) } | Select-Object -First 1
}

function Get-RconSettings {
    $text = Get-Content -LiteralPath $StartScript -Raw
    $pw = [regex]::Match($text, '\+rcon\.password\s+"([^"]*)"').Groups[1].Value
    $portMatch = [regex]::Match($text, '\+rcon\.port\s+(\d+)')
    $port = if ($portMatch.Success) { [int]$portMatch.Groups[1].Value } else { 28016 }  # Rust's default rcon.port
    return @{ Password = $pw; Port = $port }
}

# Sends one command over WebRCON and returns its reply ('' when none arrives).
function Invoke-Rcon([string]$Command) {
    $r = Get-RconSettings
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    try {
        if (-not $ws.ConnectAsync([Uri]("ws://127.0.0.1:" + $r.Port + "/" + $r.Password), [Threading.CancellationToken]::None).Wait(10000)) { return '' }
        $id = Get-Random -Minimum 1000 -Maximum 1000000
        $payload = [Text.Encoding]::UTF8.GetBytes((@{ Identifier = $id; Message = $Command; Name = 'BetterRustedUpdater' } | ConvertTo-Json -Compress))
        $ws.SendAsync([ArraySegment[byte]]$payload, 'Text', $true, [Threading.CancellationToken]::None).Wait()
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline) {
            $buf = New-Object byte[] 262144
            $sb = New-Object Text.StringBuilder
            do {
                $t = $ws.ReceiveAsync([ArraySegment[byte]]$buf, [Threading.CancellationToken]::None)
                if (-not $t.Wait(15000)) { return '' }
                [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $t.Result.Count))
            } while (-not $t.Result.EndOfMessage)
            $msg = $sb.ToString() | ConvertFrom-Json
            if ($msg.Identifier -eq $id) { return [string]$msg.Message }
        }
        return ''
    }
    catch { return '' }
    finally { $ws.Dispose() }
}

function Start-MySqlIfNeeded {
    if (-not $MySqlStart) { return }
    if (Get-NetTCPConnection -LocalPort $MySqlPort -State Listen -ErrorAction SilentlyContinue) { return }
    Write-Log "MySQL is not listening on $MySqlPort; starting $MySqlStart"
    Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', "`"$MySqlStart`"" -WorkingDirectory (Split-Path -Parent $MySqlStart) | Out-Null
    for ($i = 0; $i -lt 30 -and -not (Get-NetTCPConnection -LocalPort $MySqlPort -State Listen -ErrorAction SilentlyContinue); $i++) { Start-Sleep 2 }
}

function Start-RustServer {
    $log = Join-Path $ServerDir 'server.log'
    if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination (Join-Path $ServerDir 'server.prev.log') -Force; Remove-Item -LiteralPath $log -Force }
    # cmd /c strips the first and last quote of the line when it holds more than two, so the whole line is quoted once more.
    Start-Process -FilePath 'cmd.exe' -ArgumentList "/c `"`"$StartScript`" -logfile `"$log`"`"" -WorkingDirectory $ServerDir | Out-Null
    Write-Log 'Server started'
}

# ------------------------------------------------------------------ wipe

function Invoke-Wipe {
    Write-Log "Wipe requested: $Wipe, seed $Seed"
    $server = Get-ServerProcess
    if ($server -and -not $server.WaitForExit(300000)) {
        Write-Log 'Server did not quit within 5 minutes; killing it'
        Stop-Process -Id $server.Id -Force
        Start-Sleep 5
    }
    $text = Get-Content -LiteralPath $StartScript -Raw
    $m = [regex]::Match($text, '\+server\.identity\s+"([^"]+)"')
    if (-not $m.Success) { $m = [regex]::Match($text, '\+server\.identity\s+([^\s"^]+)') }
    if (-not $m.Success) { throw 'server.identity not found in the start script' }
    $saveDir = Join-Path $ServerDir ('server\' + $m.Groups[1].Value)
    $root = if ($BackupDir) { $BackupDir } else { Join-Path (Split-Path -Parent $ServerDir) 'backups' }
    $dest = Join-Path $root ('wipe-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $patterns = @('*.map', '*.sav', '*.sav.*')
    if ($Wipe -eq 'full') { $patterns += @('player.blueprints.*.db', 'player.blueprints.*.db-*') }
    $moved = 0
    foreach ($p in $patterns) {
        Get-ChildItem -LiteralPath $saveDir -Filter $p -File -ErrorAction SilentlyContinue | ForEach-Object {
            Move-Item -LiteralPath $_.FullName -Destination $dest
            $moved++
        }
    }
    Copy-Item -LiteralPath $StartScript -Destination $dest
    Write-Log "Moved $moved file(s) from $saveDir to $dest"
    if ($Seed -ne 'keep') {
        $newSeed = if ($Seed -eq 'random') { Get-Random -Minimum 1 -Maximum 2147483647 } else { [int64]::Parse($Seed) }
        if ($text -notmatch '\+server\.seed\s+\d+') { throw 'server.seed not found in the start script' }
        $text = [regex]::Replace($text, '\+server\.seed\s+\d+', "+server.seed $newSeed")
        Set-Content -LiteralPath $StartScript -Value $text -NoNewline -Encoding ASCII
        Write-Log "Seed set to $newSeed"
    }
}

if ($Wipe) {
    try {
        Invoke-Wipe
        Start-MySqlIfNeeded
        Start-RustServer
        exit 0
    }
    catch {
        Write-Log ('ERROR during wipe: ' + $_.Exception.Message)
        if (-not (Get-ServerProcess)) { Start-RustServer }
        exit 1
    }
    finally {
        Remove-Item -LiteralPath $LockFile -Force -ErrorAction SilentlyContinue
    }
}

# ------------------------------------------------------------------ main

$installed = ''
$stopped = $false
try {
    Start-MySqlIfNeeded
    $installed = Get-InstalledBuild
    $latest = Get-LatestBuild
    if ($installed -eq $latest -and -not $Force) {
        Write-Log "Up to date (build $installed, branch $Branch)"
        exit 0
    }
    Write-Log "Update available: build $installed -> $latest (branch $Branch)"
    if ($CheckOnly) { exit 0 }

    $server = Get-ServerProcess
    if ($server) {
        $seconds = [Math]::Max(0, $NoticeMinutes * 60)
        if ($seconds -gt 0) {
            $reply = Invoke-Rcon "betterupdate.notify $seconds Build $latest"
            if ($reply -notmatch 'countdown started') {
                Write-Log 'BetterUpdate plugin not answering; announcing in chat only'
                Invoke-Rcon "say Server Update za $NoticeMinutes minut - server se poté restartuje." | Out-Null
            }
            Write-Log "Countdown of $NoticeMinutes minutes announced"
            $end = (Get-Date).AddSeconds($seconds)
            while ((Get-Date) -lt $end) {
                Start-Sleep 5
                if ((Invoke-Rcon 'betterupdate.status') -match '^idle') { Write-Log 'Countdown cancelled in game; update postponed to the next check'; exit 0 }
            }
        }
        Write-Log 'Saving and stopping the server'
        Invoke-Rcon 'server.save' | Out-Null
        Start-Sleep 8
        Invoke-Rcon 'quit' | Out-Null
        if (-not $server.WaitForExit(180000)) {
            Write-Log 'Server did not quit in 3 minutes; killing it'
            Stop-Process -Id $server.Id -Force
            Start-Sleep 5
        }
        $stopped = $true
    }

    Write-Log 'Running install.ps1 (SteamCMD update, BetterRusted rebuild and deploy)'
    $installArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $Source 'installer\install.ps1'), '-ServerDir', $ServerDir,
        '-SteamCmdDir', $SteamCmdDir, '-Source', $Source)
    if ($Branch -ne 'public') { $installArgs += @('-Branch', $Branch) }
    $installLog = Join-Path $LogDir ('install-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
    & powershell.exe @installArgs *> $installLog
    if ($LASTEXITCODE -ne 0) {
        Write-Log "ERROR: install.ps1 failed (exit $LASTEXITCODE); see $installLog. The previous BetterRusted build stays deployed."
    }
    else {
        Write-Log "Installed build $(Get-InstalledBuild)"
        $hookLog = Join-Path $ServerDir 'betterrusted\logs\hookcheck.log'
        if (Test-Path -LiteralPath $hookLog) {
            $hookSummary = Get-Content -LiteralPath $hookLog | Where-Object { $_ -like 'Hook verification:*' } | Select-Object -Last 1
            if ($hookSummary) { Write-Log $hookSummary }
            Get-Content -LiteralPath $hookLog | Where-Object { $_ -like 'FAIL*' } | Select-Object -First 20 | ForEach-Object { Write-Log "  $_" }
        }
    }
    Start-MySqlIfNeeded
    Start-RustServer
}
catch {
    Write-Log ('ERROR: ' + $_.Exception.Message)
    if ($stopped -and -not (Get-ServerProcess)) {
        # Never leave the server down because the updater failed half-way.
        Start-RustServer
    }
    exit 1
}
finally {
    Remove-Item -LiteralPath $LockFile -Force -ErrorAction SilentlyContinue
}
