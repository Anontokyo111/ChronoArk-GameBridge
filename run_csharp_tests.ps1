param(
    [string]$GameDirectory = $env:CHRONOARK_GAME_DIRECTORY
)

$ErrorActionPreference = 'Stop'

if (-not $GameDirectory) {
    $GameDirectory = Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Chrono Ark'
}
$managed = Join-Path $GameDirectory 'ChronoArk_Data\Managed'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outDir = Join-Path $PSScriptRoot 'dist\offline-tests'
New-Item -ItemType Directory -Force $outDir | Out-Null
# Compile against the packaged observer API. Keep Harmony outside the offline runtime
# directory so the suite can still exercise the missing-Harmony fallback.
$referenceDir = Join-Path $PSScriptRoot 'dist\offline-test-references'
New-Item -ItemType Directory -Force $referenceDir | Out-Null
& (Join-Path $PSScriptRoot 'restore_harmony.ps1') -AssemblyDirectory $referenceDir

$exe = Join-Path $outDir 'CommandExecutorDynamicTests.exe'
$refs = @(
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
    'Mono.Cecil',
    'Unity.Addressables',
    'spine-unity',
    'Assembly-CSharp',
    'Assembly-CSharp-firstpass',
    'Newtonsoft.Json'
)

# Copy referenced managed DLLs next to test exe so .NET Framework runtime resolves them cleanly.
foreach ($r in $refs) {
    $srcDll = Join-Path $managed ($r + '.dll')
    if (Test-Path -LiteralPath $srcDll) {
        Copy-Item -LiteralPath $srcDll -Destination $outDir -Force
    }
}

$argsList = @('/nologo', '/target:exe', '/main:EndgameSuiteEntryPoint', '/optimize+', '/codepage:65001', ('/out:' + $exe), ('/reference:' + (Join-Path $referenceDir '0Harmony.dll')))
foreach ($r in $refs) {
    if ($r -eq 'System' -or $r -eq 'System.Core') { continue }
    $argsList += '/reference:' + (Join-Path $managed ($r + '.dll'))
}

$sources = @(& (Join-Path $PSScriptRoot 'bridge_sources.ps1'))
$sources += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests_csharp') -Filter '*.cs' -File -Recurse |
    Sort-Object FullName | ForEach-Object FullName

& $csc @argsList @sources
if ($LASTEXITCODE -ne 0) { throw "Test compilation failed" }

$env:GB_TEST_GDATA = Join-Path $GameDirectory "ChronoArk_Data\StreamingAssets\gdata.json"
& $exe
exit $LASTEXITCODE
