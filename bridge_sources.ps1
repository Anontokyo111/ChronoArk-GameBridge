# Both packages and offline tests compile the complete production source tree.
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot 'src'
foreach ($module in @('EndgameSanctuaryActions.cs', 'EndgameTrueEndingActions.cs')) {
    if (-not (Test-Path -LiteralPath (Join-Path $root "World\Endgame\$module") -PathType Leaf)) {
        throw "Required endgame module not found: $module"
    }
}
Get-ChildItem -LiteralPath $root -Filter '*.cs' -File -Recurse |
    Sort-Object FullName | ForEach-Object FullName
