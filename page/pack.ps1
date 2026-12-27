# Builds FastPage and puts everything that it needs next to it.
param([string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastPage"
cargo build --locked --release -p without-com -p without-windows
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -o $folder
if ($LASTEXITCODE -ne 0) { throw 'The build of FastPage failed.' }
foreach ($name in 'gdi32', 'user32') { Copy-Item "$PSScriptRoot/../target/release/without_windows.dll" "$folder/$name.dll" }
Get-ChildItem $folder -File | ForEach-Object { "$($_.Name) $($_.VersionInfo.FileVersion) $($_.Length)" }
