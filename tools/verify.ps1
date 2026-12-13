[CmdletBinding()]
param(
    [switch]$PythonOnly,
    [string]$GameDirectory = $env:CHRONOARK_GAME_DIRECTORY,
    [string]$Python = ''
)
$ErrorActionPreference = 'Stop'

if (-not $GameDirectory) {
    $GameDirectory = Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Chrono Ark'
}
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root ('dist/verify/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$previous = @{}
$summary = [ordered]@{ mode = 'full'; checkout = 'source-only'; passed = $false; stage = 'setup' }
if (Test-Path -LiteralPath "$root/.git") {
    $summary.checkout = (git -C $root rev-parse HEAD)
    $summary.dirty = [bool](git -C $root status --porcelain)
}
if ($PythonOnly) { $summary.mode = 'python-replay' }
Write-Host "Verification logs: $out"
Push-Location $root
try {
    foreach ($key in 'CHRONOARK_DRAW_PARITY_PATH','CHRONOARK_DRAW_PARITY_EXPORT_PATH','CHRONOARK_WORLD_PARITY_PATH') {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key)
        Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue
    }
    if (!$PythonOnly) {
        $summary.stage = 'build'
        & ./build.ps1 -GameDirectory $GameDirectory *> "$out/build.log"
        if ($LASTEXITCODE) { throw 'Build failed' }
        $summary.stage = 'csharp'
        $env:CHRONOARK_DRAW_PARITY_PATH = "$out/draw.json"
        $env:CHRONOARK_DRAW_PARITY_EXPORT_PATH = $env:CHRONOARK_DRAW_PARITY_PATH
        $env:CHRONOARK_WORLD_PARITY_PATH = "$out/world.tsv"
        & ./run_csharp_tests.ps1 -GameDirectory $GameDirectory *> "$out/csharp.log"
        if ($LASTEXITCODE) { throw 'C# tests failed' }
        $line = Get-Content "$out/csharp.log" -Tail 1
        if ($line -notmatch '^SUMMARY: passed=([1-9][0-9]*) failed=0$') { throw 'Missing C# result' }
        $summary.csharp = [int]$Matches[1]
        if ($summary.csharp -lt 507) { throw 'C# regression count below baseline' }
        foreach ($artifact in 'draw.json','world.tsv') {
            if (!(Test-Path "$out/$artifact") -or !(Get-Item "$out/$artifact").Length) { throw "Missing $artifact" }
        }
        $summary.worldPairs = (Get-Content "$out/world.tsv" | Measure-Object).Count
    }
    $summary.stage = 'python'
    $arguments = @('-X','utf8','tools/verify_python.py',"$out/python.json")
    if (!$Python) { $Python = 'py'; $arguments = @('-3.11') + $arguments }
    & $Python @arguments *> "$out/python.log"
    $code = $LASTEXITCODE
    if (Test-Path "$out/python.json") {
        $result = Get-Content "$out/python.json" -Raw | ConvertFrom-Json
        $summary.python = $result.tests
        $summary.skipped = $result.skipped.Count
    }
    if ($code -or !$summary.python -or $summary.skipped) { throw 'Python regression or parity failed' }
    $summary.passed = $true
    $summary.stage = 'complete'
} finally {
    foreach ($key in $previous.Keys) {
        if ($null -eq $previous[$key]) { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    }
    Pop-Location
    $summary | ConvertTo-Json | Set-Content "$out/summary.json" -Encoding utf8
    $summary | ConvertTo-Json
}
