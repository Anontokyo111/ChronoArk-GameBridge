param(
    [Parameter(Mandatory = $true)]
    [string]$AssemblyDirectory,
    [string]$LicenseDirectory
)

$ErrorActionPreference = 'Stop'
# Chrono Ark loads DLLs in Assemblies before starting the plugin.
$harmonyPackage = Join-Path $PSScriptRoot 'dist\lib.harmony.2.4.3.nupkg'
$harmonyHash = 'F07AF11A0D62447E7E1B6E3FCF1E28FC75D9F8D1ABF2D6EE79AABCDC4DB43E88'
if (-not (Test-Path -LiteralPath $harmonyPackage) -or
    (Get-FileHash -LiteralPath $harmonyPackage -Algorithm SHA256).Hash -ne $harmonyHash) {
    $download = "$harmonyPackage.download"
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 45 -Uri 'https://api.nuget.org/v3-flatcontainer/lib.harmony/2.4.3/lib.harmony.2.4.3.nupkg' -OutFile $download
    if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $harmonyHash) {
        throw 'Harmony package checksum mismatch.'
    }
    Move-Item -LiteralPath $download -Destination $harmonyPackage -Force
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($harmonyPackage)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/net472/0Harmony.dll'),
        (Join-Path $AssemblyDirectory '0Harmony.dll'), $true)
    if ($LicenseDirectory) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('LICENSE'),
            (Join-Path $LicenseDirectory 'LICENSE.Harmony.txt'), $true)
    }
}
finally { $archive.Dispose() }
