#Requires -Version 7.0
# Builds FastPage and puts everything that it needs next to it.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastPage"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
# So it is built under another name and gets its own as the very last step: a run that is broken off, with Ctrl+C or by
# being ended, does not come that far.
$part = "$folder.part"
# The licences are unpacked under a name of our own: a folder "pdfium" may be the person's.
$unpacked = "$part.unpacked"
# The package has PDFium, but not its licences and those of what is compiled into it. They are downloaded under another
# name, so that a download that is broken off does not pass for the whole file.
$pdfium = "$Output/pdfium-8230.tgz"
$download = "$pdfium.part"
$discard = $folder, $part, $unpacked, $download
trap {
    Remove-Item -LiteralPath $discard -Recurse -Force -ErrorAction Ignore
    foreach ($left in $discard) {
        if (Test-Path -LiteralPath $left) { Write-Warning "$left could not be removed. It is not a finished build; delete it." }
    }
    break
}
foreach ($old in $discard) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }
& "$PSScriptRoot/../sandbox/own-flags.ps1" -Builds without_com, without_windows
cargo build --locked --release -p without-com -p without-windows
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -File "$PSScriptRoot/../target/release/without_windows.dll"
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -p:RestoreLockedMode=true -o $part
if ($LASTEXITCODE -ne 0) { throw 'The build of FastPage failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -DotNet -File "$part/FastPage.exe"
Get-ChildItem -LiteralPath $part | Where-Object Name -like '*.pdb' | Remove-Item -ErrorAction Ignore

if (-not (Test-Path -LiteralPath $pdfium)) {
    Invoke-WebRequest 'https://github.com/bblanchon/pdfium-binaries/releases/download/chromium%2F8230/pdfium-win-x64.tgz' -OutFile $download
    Move-Item -LiteralPath $download -Destination $pdfium
}
if ((Get-FileHash -LiteralPath $pdfium -Algorithm SHA256).Hash -ne '87e9e231c61305fb571cd18e2fa19f9d95a2f3604bd2214a82153da9bfaebdfa') { Remove-Item -LiteralPath $pdfium; throw 'The download with the licences does not have the expected checksum.' }
New-Item $unpacked -ItemType Directory | Out-Null
tar -xf $pdfium -C $unpacked
if ($LASTEXITCODE -ne 0) { throw 'The licences cannot be unpacked.' }
if ((Get-FileHash -LiteralPath "$unpacked/bin/pdfium.dll").Hash -ne (Get-FileHash -LiteralPath "$part/pdfium.dll").Hash) { throw 'The licences belong to another PDFium.' }
New-Item "$part/licenses/pdfium" -ItemType Directory -Force | Out-Null
Get-ChildItem -LiteralPath "$unpacked/licenses" -Force | Copy-Item -Destination "$part/licenses/pdfium" -Force
Remove-Item -LiteralPath $unpacked -Recurse -Force -ErrorAction Ignore
if (Test-Path -LiteralPath $unpacked) { Write-Warning "$unpacked could not be removed; delete it." }

foreach ($name in 'gdi32', 'user32') { Copy-Item -LiteralPath "$PSScriptRoot/../target/release/without_windows.dll" -Destination "$part/$name.dll" }
Rename-Item -LiteralPath $part -NewName FastPage
# It is finished now, and stays whatever fails from here on.
$discard = @($unpacked)
Get-ChildItem -LiteralPath $folder -File | ForEach-Object { "$($_.Name) $($_.VersionInfo.FileVersion) $($_.Length)" }
