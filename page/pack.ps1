#Requires -Version 7.0
# Builds FastPage and puts everything that it needs next to it.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastPage"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
trap {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction Ignore
    if (Test-Path -LiteralPath $folder) { Write-Warning "$folder could not be removed. It is not a finished build; delete it." }
    break
}
if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
& "$PSScriptRoot/../sandbox/own-flags.ps1" -Builds without_com, without_windows
cargo build --locked --release -p without-com -p without-windows
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -File "$PSScriptRoot/../target/release/without_windows.dll"
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -p:RestoreLockedMode=true -o $folder
if ($LASTEXITCODE -ne 0) { throw 'The build of FastPage failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -DotNet -File "$folder/FastPage.exe"

# The package has PDFium, but not its licences and those of what is compiled into it.
$pdfium = "$Output/pdfium-8230.tgz"
if (-not (Test-Path $pdfium)) { Invoke-WebRequest 'https://github.com/bblanchon/pdfium-binaries/releases/download/chromium%2F8230/pdfium-win-x64.tgz' -OutFile $pdfium }
if ((Get-FileHash $pdfium -Algorithm SHA256).Hash -ne '87e9e231c61305fb571cd18e2fa19f9d95a2f3604bd2214a82153da9bfaebdfa') { Remove-Item $pdfium; throw 'The download with the licences does not have the expected checksum.' }
New-Item "$Output/pdfium" -ItemType Directory -Force | Out-Null
tar -xf $pdfium -C "$Output/pdfium"
if ($LASTEXITCODE -ne 0) { throw 'The licences cannot be unpacked.' }
if ((Get-FileHash "$Output/pdfium/bin/pdfium.dll").Hash -ne (Get-FileHash "$folder/pdfium.dll").Hash) { throw 'The licences belong to another PDFium.' }
New-Item "$folder/licenses/pdfium" -ItemType Directory -Force | Out-Null
Copy-Item "$Output/pdfium/licenses/*" "$folder/licenses/pdfium" -Force

foreach ($name in 'gdi32', 'user32') { Copy-Item "$PSScriptRoot/../target/release/without_windows.dll" "$folder/$name.dll" }
Get-ChildItem $folder -File | ForEach-Object { "$($_.Name) $($_.VersionInfo.FileVersion) $($_.Length)" }
