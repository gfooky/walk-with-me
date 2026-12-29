# Builds the plugin and creates the two release zips in dist/:
#   TWDLocalCoop-<version>-full.zip    BepInEx + the mod: extract into the game folder
#   TWDLocalCoop-<version>-plugin.zip  the mod only, for people who already have BepInEx
# BepInEx is taken from the game install the project builds against.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$game = $env:TWD_GAME_DIR
$props = Join-Path $root 'GameDir.props'
if (Test-Path $props) { $game = ([xml](Get-Content $props)).Project.PropertyGroup.GameDir }
if (-not $game -or -not (Test-Path (Join-Path $game 'TWD.exe'))) { throw 'Game folder not found: set GameDir.props or TWD_GAME_DIR.' }

dotnet build (Join-Path $root 'src') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$source = Get-Content (Join-Path $root 'src\Plugin.cs') -Raw
$version = [regex]::Match($source, 'Version = "([^"]+)"').Groups[1].Value
if (-not $version) { throw 'Version not found in Plugin.cs.' }

$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

function Add-File($from, $to) {
    New-Item -ItemType Directory -Force (Split-Path $to -Parent) | Out-Null
    Copy-Item -LiteralPath $from -Destination $to -Force
}

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function New-Zip($folder, $zip) {
    # Not Compress-Archive: Windows PowerShell writes "\" in entry names, which breaks other unzippers.
    if (Test-Path $zip) { Remove-Item $zip -Force }
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in Get-ChildItem $folder -Recurse -File -Force) {
            $name = $file.FullName.Substring($folder.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name, 'Optimal')
        }
    } finally { $archive.Dispose() }
    Get-Item $zip | Select-Object Name, Length
}

$dll = Join-Path $root 'src\bin\Release\netstandard2.1\TWDLocalCoop.dll'
foreach ($kind in 'plugin', 'full') {
    $out = Join-Path $stage $kind
    $mod = Join-Path $out 'BepInEx\plugins\TWDLocalCoop'
    Add-File $dll (Join-Path $mod 'TWDLocalCoop.dll')
    Add-File (Join-Path $root 'LICENSE') (Join-Path $mod 'LICENSE.txt')
    if ($kind -eq 'full') {
        foreach ($f in Get-ChildItem (Join-Path $game 'BepInEx\core') -File) { Add-File $f.FullName (Join-Path $out "BepInEx\core\$($f.Name)") }
        foreach ($f in 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version') { Add-File (Join-Path $game $f) (Join-Path $out $f) }
        Add-File (Join-Path $PSScriptRoot 'INSTALL.txt') (Join-Path $mod 'INSTALL.txt')
        Add-File (Join-Path $PSScriptRoot 'LGPL-2.1.txt') (Join-Path $mod 'licenses\LGPL-2.1.txt')
        Add-File (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt') (Join-Path $mod 'licenses\THIRD-PARTY-NOTICES.txt')
    }
    New-Zip $out (Join-Path $dist "TWDLocalCoop-$version-$kind.zip")
}
Remove-Item $stage -Recurse -Force
