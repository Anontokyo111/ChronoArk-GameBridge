param(
    [string]$GameDirectory = $env:CHRONOARK_GAME_DIRECTORY,
    [switch]$Deploy
)

$ErrorActionPreference = 'Stop'

if (-not $GameDirectory) {
    $GameDirectory = Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Chrono Ark'
}

$managed = Join-Path $GameDirectory 'ChronoArk_Data\Managed'
if (-not (Test-Path -LiteralPath $managed)) {
    throw "Chrono Ark Managed directory not found: $managed"
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler not found: $csc"
}

$modId = 'LocalResearch_ChronoArkGameBridge'
$package = Join-Path $PSScriptRoot ("dist\" + $modId)
$assemblies = Join-Path $package 'Assemblies'
New-Item -ItemType Directory -Force $assemblies | Out-Null

& (Join-Path $PSScriptRoot 'restore_harmony.ps1') -AssemblyDirectory $assemblies -LicenseDirectory $package

$refs = @(
    'mscorlib',
    'System',
    'System.Core',
    'netstandard',
    'UnityEngine',
    'UnityEngine.CoreModule',
    'UnityEngine.InputModule',
    'UnityEngine.IMGUIModule',
    'UnityEngine.AnimationModule',
    'UnityEngine.Physics2DModule',
    'UnityEngine.UI',
    'UnityEngine.UIModule',
    'Unity.TextMeshPro',
    'DOTween',
    'Unity.Addressables',
    'spine-unity',
    'Assembly-CSharp',
    'Assembly-CSharp-firstpass',
    'Newtonsoft.Json'
)

$outDll = Join-Path $assemblies 'ChronoArkGameBridge.dll'
$arguments = @(
    '/nologo',
    '/target:library',
    '/noconfig',
    '/nostdlib+',
    '/optimize+',
    '/warn:4',
    '/codepage:65001',
    ('/out:' + $outDll),
    ('/reference:' + (Join-Path $assemblies '0Harmony.dll'))
)

foreach ($ref in $refs) {
    $dllPath = Join-Path $managed ($ref + '.dll')
    if (-not (Test-Path -LiteralPath $dllPath)) {
        throw "Required game assembly not found: $dllPath"
    }
    $arguments += '/reference:' + $dllPath
}

$sources = @(& (Join-Path $PSScriptRoot 'bridge_sources.ps1'))

& $csc @arguments @sources
if ($LASTEXITCODE -ne 0) {
    throw "C# compilation failed with exit code $LASTEXITCODE"
}

Write-Output ("Compiled C# source files: " + $sources.Count)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ChronoArkMod.json') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'release/cover.png') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination (Join-Path $package 'LICENSE.GameBridge.txt') -Force
Write-Output ("Built mod package: " + $package)

if ($Deploy) {
    $modRoot = Join-Path $GameDirectory 'Mod'
    $targetDir = Join-Path $modRoot $modId
    New-Item -ItemType Directory -Force $targetDir | Out-Null
    Copy-Item -Path (Join-Path $package '*') -Destination $targetDir -Recurse -Force
    Write-Output ("Deployed mod package to: " + $targetDir)
}
