#Requires -Version 7.0
# Builds FastPage and puts everything that it needs next to it.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastPage"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
# So it is built under another name and gets its own as the very last step: a run that is broken off, with Ctrl+C or by
# being ended, does not come that far.
$part = "$folder.part"
trap {
    Remove-Item -LiteralPath $folder, $part -Recurse -Force -ErrorAction Ignore
    foreach ($left in $folder, $part) {
        if (Test-Path -LiteralPath $left) { Write-Warning "$left could not be removed. It is not a finished build; delete it." }
    }
    break
}
foreach ($old in $folder, $part) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }
& "$PSScriptRoot/../sandbox/own-flags.ps1" -Builds without_com, without_windows
cargo build --locked --release -p without-com -p without-windows
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -File "$PSScriptRoot/../target/release/without_windows.dll"
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -p:RestoreLockedMode=true -o $part
if ($LASTEXITCODE -ne 0) { throw 'The build of FastPage failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -DotNet -File "$part/FastPage.exe"

# The package has PDFium, but not its licences and those of what is compiled into it.
$pdfium = "$Output/pdfium-8230.tgz"
if (-not (Test-Path $pdfium)) { Invoke-WebRequest 'https://github.com/bblanchon/pdfium-binaries/releases/download/chromium%2F8230/pdfium-win-x64.tgz' -OutFile $pdfium }
if ((Get-FileHash $pdfium -Algorithm SHA256).Hash -ne '87e9e231c61305fb571cd18e2fa19f9d95a2f3604bd2214a82153da9bfaebdfa') { Remove-Item $pdfium; throw 'The download with the licences does not have the expected checksum.' }
# Without what an earlier version has unpacked there, such as a licence that no longer belongs to it.
if (Test-Path -LiteralPath "$Output/pdfium") { Remove-Item -LiteralPath "$Output/pdfium" -Recurse -Force }
New-Item "$Output/pdfium" -ItemType Directory -Force | Out-Null
tar -xf $pdfium -C "$Output/pdfium"
if ($LASTEXITCODE -ne 0) { throw 'The licences cannot be unpacked.' }
if ((Get-FileHash "$Output/pdfium/bin/pdfium.dll").Hash -ne (Get-FileHash "$part/pdfium.dll").Hash) { throw 'The licences belong to another PDFium.' }
New-Item "$part/licenses/pdfium" -ItemType Directory -Force | Out-Null
Copy-Item "$Output/pdfium/licenses/*" "$part/licenses/pdfium" -Force

foreach ($name in 'gdi32', 'user32') { Copy-Item "$PSScriptRoot/../target/release/without_windows.dll" "$part/$name.dll" }
Rename-Item -LiteralPath $part -NewName FastPage
Get-ChildItem $folder -File | ForEach-Object { "$($_.Name) $($_.VersionInfo.FileVersion) $($_.Length)" }
