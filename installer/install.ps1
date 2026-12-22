<#
.SYNOPSIS
    BetterRusted installer for Windows.

.DESCRIPTION
    Installs or updates RustDedicated through SteamCMD (anonymous login), builds BetterRusted against
    that server's Managed assemblies and deploys it. Safe to run again for updates: config, plugins,
    native and logs under <server>\betterrusted are never touched.

.EXAMPLE
    .\installer\install.ps1 -ServerDir C:\rustserver

.EXAMPLE
    .\installer\install.ps1 -ServerDir C:\rustserver -Branch staging -Validate
#>
[CmdletBinding()]
param(
    [string]$ServerDir = (Join-Path (Get-Location) 'rustserver'),
    [string]$SteamCmdDir = 'C:\steamcmd',
    [string]$Branch = '',
    [switch]$Validate,
    [switch]$SkipServer,
    [string]$Source = '',
    [string]$Package = '',
    [string]$Pack = '',
    [switch]$SelfContainedCompiler,
    [switch]$SkipBetterRusted,
    [switch]$NoStartScript,
    [switch]$SkipHookCheck,
    [switch]$NativePlugins,
    [switch]$StrictHooks,
    [switch]$Force
)

Set-StrictMode -Version 3
# $PSScriptRoot is empty inside param() defaults on Windows PowerShell 5.1, so the default is resolved here.
if (-not $Source) { $Source = Split-Path -Parent $PSScriptRoot }
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$RustAppId = 258550
$SteamCmdUrl = 'https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip'
$SteamRetries = 3

function Write-Step([string]$Message) { Write-Host "[betterrusted] $Message" }
function Write-Warn([string]$Message) { Write-Warning "[betterrusted] $Message" }
function Stop-Install([string]$Message) { Write-Host "[betterrusted] ERROR: $Message" -ForegroundColor Red; exit 1 }

function Resolve-Dir([string]$Path) {
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    return (Resolve-Path -LiteralPath $Path).ProviderPath
}

if ($env:OS -ne 'Windows_NT') { Stop-Install 'install.ps1 is for Windows. Use install.sh on Linux.' }
if ($Branch -and $Branch -notmatch '^[A-Za-z0-9._-]+$') { Stop-Install "Invalid branch name: $Branch" }
if ($Package -and $Pack) { Stop-Install '-Pack builds a package; it cannot be combined with -Package' }

$ServerDir = Resolve-Dir $ServerDir
$ManagedDir = Join-Path $ServerDir 'RustDedicated_Data\Managed'
$ServerExe = Join-Path $ServerDir 'RustDedicated.exe'

$running = Get-Process -Name RustDedicated -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and ($_.Path -ieq $ServerExe) }
if ($running) {
    if ($Force) { Write-Warn "RustDedicated in $ServerDir is running; files in use may not update correctly." }
    else { Stop-Install "RustDedicated in $ServerDir is running. Stop it first or pass -Force." }
}

# ---------------------------------------------------------------- SteamCMD

function Install-SteamCmd {
    $script:SteamCmdDir = Resolve-Dir $SteamCmdDir
    $exe = Join-Path $script:SteamCmdDir 'steamcmd.exe'
    if (Test-Path -LiteralPath $exe) { return $exe }
    Write-Step "Downloading SteamCMD to $script:SteamCmdDir"
    $zip = Join-Path ([System.IO.Path]::GetTempPath()) ("steamcmd-" + [guid]::NewGuid().ToString('N') + '.zip')
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $SteamCmdUrl -OutFile $zip -UseBasicParsing
        Expand-Archive -LiteralPath $zip -DestinationPath $script:SteamCmdDir -Force
    }
    catch { Stop-Install "SteamCMD download failed ($SteamCmdUrl): $($_.Exception.Message)" }
    finally { Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue }
    if (-not (Test-Path -LiteralPath $exe)) { Stop-Install 'steamcmd.exe missing after extraction.' }
    return $exe
}

function Update-Server {
    $exe = Install-SteamCmd
    $steamArgs = @('+force_install_dir', $ServerDir, '+login', 'anonymous', '+app_update', "$RustAppId")
    if ($Branch) { $steamArgs += @('-beta', $Branch) }
    if ($Validate) { $steamArgs += 'validate' }
    $steamArgs += '+quit'

    for ($attempt = 1; $attempt -le $SteamRetries; $attempt++) {
        $label = if ($Branch) { " (branch $Branch)" } else { '' }
        Write-Step "SteamCMD app_update $RustAppId$label, attempt $attempt/$SteamRetries"
        $output = & $exe @steamArgs 2>&1 | ForEach-Object { $line = "$_"; Write-Host $line; $line }
        $exit = $LASTEXITCODE
        $success = ($output | Select-String -SimpleMatch "Success! App '$RustAppId'" -Quiet)
        if ($success -and (Test-Path -LiteralPath $ServerExe)) {
            Write-Step "RustDedicated is up to date in $ServerDir"
            return
        }
        Write-Warn "SteamCMD did not report success (exit $exit)."
        Start-Sleep -Seconds ($attempt * 5)
    }
    Stop-Install "RustDedicated install failed after $SteamRetries attempts. Run again, or add -Validate."
}

if (-not $SkipServer) { Update-Server } else { Write-Step 'Skipping SteamCMD (-SkipServer)' }

if ($SkipBetterRusted) {
    Write-Step 'Skipping BetterRusted (-SkipBetterRusted)'
    exit 0
}

if (-not (Test-Path -LiteralPath $ManagedDir)) { Stop-Install "$ManagedDir not found. Install the server first (omit -SkipServer)." }

# ---------------------------------------------------------------- package

$Stage = Join-Path ([System.IO.Path]::GetTempPath()) ("betterrusted-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $Stage | Out-Null

function Invoke-DotNet([string[]]$Arguments, [string]$Failure) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { Stop-Install $Failure }
}

# Resolves every hook manifest entry and hand-written patch target against the game build. Manifest hooks are resolved
# at server start, so a failing entry only disables that hook; the report goes to betterrusted\logs\hookcheck.log.
# With -StrictHooks a failure stops the install and the previous BetterRusted build stays deployed.
$script:HookReport = $null
function Test-Hooks([string]$lib) {
    Write-Step 'Checking hook targets against the game build'
    $tool = Join-Path $Stage 'hookverify'
    Invoke-DotNet @('build', (Join-Path $Source 'tools\BetterRusted.HookVerify'), '-c', 'Release', '-nologo', '-v', 'quiet',
        "-p:RustManagedDir=$ManagedDir", '-o', $tool) 'Hook checker build failed.'
    $manifests = @(Get-ChildItem -LiteralPath (Join-Path $Source 'src\BetterRusted.Rust\Hooks\manifest') -Filter '*.json' | ForEach-Object { $_.FullName })
    $report = & (Join-Path $tool 'BetterRusted.HookVerify.exe') verify $ManagedDir @manifests --patches (Join-Path $lib 'BetterRusted.Rust.dll')
    $code = $LASTEXITCODE
    $script:HookReport = $report
    $summary = $report | Where-Object { $_ -like 'Hook verification:*' } | Select-Object -Last 1
    if ($code -eq 0) {
        Write-Step $summary
        return
    }
    $report | Where-Object { $_ -like 'FAIL*' } | Select-Object -First 20 | ForEach-Object { Write-Warn $_ }
    if ($StrictHooks) { Stop-Install "$summary. -StrictHooks is set: nothing was deployed." }
    Write-Warn "$summary. The failing hooks stay inactive on this game build; everything else works."
}

# Builds native/plugins with CMake (Visual Studio or any generator CMake finds) into the stage (-NativePlugins only).
function Build-NativePlugins {
    if (-not (Get-Command cmake -ErrorAction SilentlyContinue)) { Stop-Install '-NativePlugins needs cmake.' }
    Write-Step 'Building native plugins'
    $build = Join-Path $Stage 'native-build'
    & cmake -S (Join-Path $Source 'native\plugins') -B $build | Out-Null
    if ($LASTEXITCODE -ne 0) { Stop-Install 'CMake configure failed.' }
    & cmake --build $build --config Release
    if ($LASTEXITCODE -ne 0) { Stop-Install 'Native plugin build failed.' }
    $out = Join-Path $Stage 'betterrusted\native'
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Copy-Item -Path (Join-Path $build 'out\*.dll') -Destination $out
}

function Build-Package {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Stop-Install 'The .NET 8 SDK is required to build BetterRusted (or pass -Package).'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $Source 'BetterRusted.sln'))) { Stop-Install "$Source is not a BetterRusted source tree." }
    $harmony = Join-Path $Stage 'HarmonyMods'
    $lib = Join-Path $Stage 'betterrusted\lib'
    New-Item -ItemType Directory -Force -Path $harmony, $lib | Out-Null

    Write-Step "Building BetterRusted against $ManagedDir"
    Invoke-DotNet @('publish', (Join-Path $Source 'src\BetterRusted.Bootstrap'), '-c', 'Release', '-nologo', '-v', 'quiet',
        "-p:RustManagedDir=$ManagedDir", '-o', $lib) 'BetterRusted build failed.'
    if (-not (Test-Path -LiteralPath (Join-Path $lib 'BetterRusted.Rust.dll'))) {
        Stop-Install "BetterRusted.Rust was not built; the game assemblies in $ManagedDir were not found or did not compile."
    }

    if (-not $SkipHookCheck) { Test-Hooks $lib }

    $selfContained = if ($SelfContainedCompiler) { 'true' } else { 'false' }
    Write-Step 'Building the C# plugin compiler'
    Invoke-DotNet @('publish', (Join-Path $Source 'src\BetterRusted.Compiler'), '-c', 'Release', '-nologo', '-v', 'quiet',
        '-r', 'win-x64', '--self-contained', $selfContained, '-o', (Join-Path $lib 'compiler\win-x64')) 'Compiler build failed.'

    Move-Item -LiteralPath (Join-Path $lib 'BetterRusted.Bootstrap.dll') -Destination $harmony
    $pdb = Join-Path $lib 'BetterRusted.Bootstrap.pdb'
    if (Test-Path -LiteralPath $pdb) { Move-Item -LiteralPath $pdb -Destination $harmony }
    Remove-Item -LiteralPath (Join-Path $lib 'BetterRusted.Bootstrap.xml') -Force -ErrorAction SilentlyContinue

    # The server provides these; a second copy in lib would never be loaded.
    Get-ChildItem -LiteralPath $lib -Filter '*.dll' -File | Where-Object { Test-Path -LiteralPath (Join-Path $ManagedDir $_.Name) } | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Force
        Remove-Item -LiteralPath ([System.IO.Path]::ChangeExtension($_.FullName, '.pdb')) -Force -ErrorAction SilentlyContinue
    }
    Get-ChildItem -LiteralPath $lib -Filter '*.deps.json' -File | Remove-Item -Force
}

function Expand-Package {
    if (Test-Path -LiteralPath $Package -PathType Container) {
        Copy-Item -Path (Join-Path $Package '*') -Destination $Stage -Recurse -Force
    }
    elseif (Test-Path -LiteralPath $Package -PathType Leaf) {
        Expand-Archive -LiteralPath $Package -DestinationPath $Stage -Force
    }
    else { Stop-Install "Package not found: $Package" }
}

try {
    if ($Package) {
        Write-Step "Using package $Package"
        Expand-Package
    }
    else {
        Build-Package
        if ($NativePlugins) { Build-NativePlugins }
    }

    if (-not (Test-Path -LiteralPath (Join-Path $Stage 'HarmonyMods\BetterRusted.Bootstrap.dll'))) { Stop-Install 'Package has no HarmonyMods\BetterRusted.Bootstrap.dll.' }
    if (-not (Test-Path -LiteralPath (Join-Path $Stage 'betterrusted\lib'))) { Stop-Install 'Package has no betterrusted\lib folder.' }

    if ($Pack) {
        $packPath = [System.IO.Path]::GetFullPath($Pack)
        Remove-Item -LiteralPath $packPath -Force -ErrorAction SilentlyContinue
        Compress-Archive -Path (Join-Path $Stage 'HarmonyMods'), (Join-Path $Stage 'betterrusted') -DestinationPath $packPath
        Write-Step "Package written to $packPath"
    }

    # ------------------------------------------------------------ deploy

    $br = Join-Path $ServerDir 'betterrusted'
    foreach ($d in @((Join-Path $ServerDir 'HarmonyMods'), (Join-Path $br 'plugins'), (Join-Path $br 'native'), (Join-Path $br 'config'), (Join-Path $br 'logs'))) {
        New-Item -ItemType Directory -Force -Path $d | Out-Null
    }
    $libDir = Join-Path $br 'lib'
    $libNew = Join-Path $br 'lib.new'
    $libOld = Join-Path $br 'lib.old'
    foreach ($d in @($libNew, $libOld)) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
    Copy-Item -LiteralPath (Join-Path $Stage 'betterrusted\lib') -Destination $libNew -Recurse
    if (Test-Path -LiteralPath $libDir) { Rename-Item -LiteralPath $libDir -NewName 'lib.old' }
    Rename-Item -LiteralPath $libNew -NewName 'lib'
    if (Test-Path -LiteralPath $libOld) { Remove-Item -LiteralPath $libOld -Recurse -Force }

    Copy-Item -LiteralPath (Join-Path $Stage 'HarmonyMods\BetterRusted.Bootstrap.dll') -Destination (Join-Path $ServerDir 'HarmonyMods') -Force
    $stagePdb = Join-Path $Stage 'HarmonyMods\BetterRusted.Bootstrap.pdb'
    if (Test-Path -LiteralPath $stagePdb) { Copy-Item -LiteralPath $stagePdb -Destination (Join-Path $ServerDir 'HarmonyMods') -Force }
    # Native plugins: replaced files are copied to betterrusted\backups\native-<time>; the server hot-reloads changed libraries.
    $stagedNative = Join-Path $Stage 'betterrusted\native'
    if (Test-Path -LiteralPath $stagedNative) {
        $nativeBackup = Join-Path $br ('backups\native-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        foreach ($f in Get-ChildItem -LiteralPath $stagedNative -Filter '*.dll') {
            $dest = Join-Path $br ('native\' + $f.Name)
            if (Test-Path -LiteralPath $dest) {
                New-Item -ItemType Directory -Force -Path $nativeBackup | Out-Null
                Copy-Item -LiteralPath $dest -Destination $nativeBackup -Force
            }
            Copy-Item -LiteralPath $f.FullName -Destination $dest -Force
        }
        Write-Step "Native plugins deployed to $(Join-Path $br 'native')"
    }

    # The wipe scheduler starts updater.ps1 -Wipe from the server; keep a copy next to the deployed framework.
    $tools = Join-Path $br 'tools'
    New-Item -ItemType Directory -Force -Path $tools | Out-Null
    Copy-Item -LiteralPath (Join-Path $Source 'installer\updater.ps1') -Destination $tools -Force -ErrorAction SilentlyContinue
    if ($script:HookReport) {
        Set-Content -LiteralPath (Join-Path $br 'logs\hookcheck.log') -Value $script:HookReport -Encoding UTF8
    }
    Write-Step "BetterRusted deployed to $ServerDir"
}
finally {
    Remove-Item -LiteralPath $Stage -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $NoStartScript) {
    $startFile = Join-Path $ServerDir 'start-server.bat'
    if (Test-Path -LiteralPath $startFile) {
        Write-Step "Keeping existing $startFile"
    }
    else {
        $bytes = New-Object byte[] 18
        $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        $rng.GetBytes($bytes)
        $rng.Dispose()
        $rcon = ([Convert]::ToBase64String($bytes) -replace '[/+=]', '')
        $lines = @(
            '@echo off',
            'rem Generated by the BetterRusted installer. Edit freely; the installer never overwrites this file.',
            'cd /d "%~dp0"',
            '"%~dp0RustDedicated.exe" -batchmode -nographics ^',
            '  +server.identity "betterrusted" ^',
            '  +server.hostname "BetterRusted server" ^',
            '  +server.port 28015 ^',
            '  +server.queryport 28016 ^',
            '  +rcon.port 28017 ^',
            '  +rcon.web 1 ^',
            "  +rcon.password `"$rcon`" ^",
            '  +server.maxplayers 50 ^',
            '  +server.worldsize 3000 ^',
            '  +server.seed 12345 %*'
        )
        Set-Content -LiteralPath $startFile -Value $lines -Encoding ASCII
        Write-Step "Created $startFile (RCON password generated; it is stored in that file)"
    }
}

Write-Host ''
Write-Step 'Done.'
Write-Host '  Next steps:'
Write-Host '  1. Create the MySQL database and user (docs\INSTALL.md, section 3).'
Write-Host "  2. Start the server once; it writes $ServerDir\betterrusted\config\betterrusted.json."
Write-Host '  3. Stop it, set mysql.password in that file, start again.'
Write-Host '  4. Open http://<server>:8777/ and log in as admin / admin to set a new password.'
Write-Host '  To update the game and BetterRusted later, stop the server and run this installer again.'
