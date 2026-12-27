# Builds FastPage and puts everything that it needs next to it.
param([string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
# Cargo would ignore the flags of .cargo/config.toml: static runtime, control flow guard, load only from the system folder.
if ($null -ne $env:RUSTFLAGS -or $null -ne $env:CARGO_ENCODED_RUSTFLAGS) { throw 'Unset RUSTFLAGS and CARGO_ENCODED_RUSTFLAGS first.' }
$folder = "$Output/FastPage"
cargo build --locked --release -p without-com -p without-windows
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
# Not while publishing: for one system it needs packages that a lock file does not have.
dotnet restore "$PSScriptRoot/reader" --locked-mode
if ($LASTEXITCODE -ne 0) { throw 'The packages are not the ones in the lock file.' }
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -o $folder
if ($LASTEXITCODE -ne 0) { throw 'The build of FastPage failed.' }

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
