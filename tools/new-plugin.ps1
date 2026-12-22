<#
.SYNOPSIS
    Creates a BetterRusted plugin from templates/: native (C++), csharp (BetterPlugin) or oxide (RustPlugin).
.DESCRIPTION
    native: native/plugins/<Name>/<Name>.cpp + <Name>.manifest.json and a br_add_plugin(<Name>) line in native/plugins/CMakeLists.txt.
    csharp, oxide: <OutDir>/<Name>.cs (default: current folder). Copy it to betterrusted/plugins or betterrusted/oxide/plugins.
.EXAMPLE
    .\tools\new-plugin.ps1 -Name RaidAlarm -Kind native -Author "Me"
#>
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Z][A-Za-z0-9]{1,63}$')][string]$Name,
    [Parameter(Mandatory = $true)][ValidateSet('native', 'csharp', 'oxide')][string]$Kind,
    [string]$Author = 'unknown',
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$lower = $Name.ToLowerInvariant()
function Expand-Template([string]$src, [string]$dest) {
    if (Test-Path -LiteralPath $dest) { throw "$dest already exists" }
    $text = [IO.File]::ReadAllText($src).Replace('__NAME__', $Name).Replace('__LOWER__', $lower).Replace('__AUTHOR__', $Author)
    [IO.File]::WriteAllText($dest, $text, (New-Object Text.UTF8Encoding($false)))
    Write-Host "Created $dest"
}
if ($Kind -eq 'native') {
    $dir = Join-Path $repo "native\plugins\$Name"
    if (Test-Path -LiteralPath $dir) { throw "$dir already exists" }
    New-Item -ItemType Directory -Path $dir | Out-Null
    Expand-Template (Join-Path $repo 'templates\native\__NAME__.cpp') (Join-Path $dir "$Name.cpp")
    Expand-Template (Join-Path $repo 'templates\native\__NAME__.manifest.json') (Join-Path $dir "$Name.manifest.json")
    $cmake = Join-Path $repo 'native\plugins\CMakeLists.txt'
    Add-Content -LiteralPath $cmake -Value "br_add_plugin($Name)" -Encoding UTF8
    Write-Host "Added br_add_plugin($Name) to $cmake. Build: cmake --build build/plugins --config Release"
    Write-Host "Deploy $Name.dll and $Name.manifest.json (from native/plugins/$Name) to betterrusted/native/."
}
else {
    $target = if ($OutDir) { $OutDir } else { (Get-Location).Path }
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Expand-Template (Join-Path $repo "templates\$Kind\__NAME__.cs") (Join-Path $target "$Name.cs")
    $where = if ($Kind -eq 'oxide') { 'betterrusted/oxide/plugins' } else { 'betterrusted/plugins' }
    Write-Host "Copy $Name.cs to $where on the server; it compiles and loads on save."
}
