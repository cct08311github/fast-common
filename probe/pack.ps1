# Builds the program folder and the zip file of the probe.
param([string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
# Cargo would ignore the flags of .cargo/config.toml: static runtime, control flow guard, load only from the system folder.
if ($null -ne $env:RUSTFLAGS -or $null -ne $env:CARGO_ENCODED_RUSTFLAGS) { throw 'Unset RUSTFLAGS and CARGO_ENCODED_RUSTFLAGS first.' }
$root = (Resolve-Path "$PSScriptRoot/..").Path
$folder = "$Output/FastProbe"
cargo build --locked --release -p fast-sandbox -p without-com
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
foreach ($part in @{ project = 'app'; to = $folder }, @{ project = 'reader'; to = "$folder/reader" }) {
    # Not while publishing: for one system it needs packages that a lock file does not have.
    dotnet restore "$root/probe/$($part.project)" --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'The packages are not the ones in the lock file.' }
    dotnet publish "$root/probe/$($part.project)" -c Release -r win-x64 -o $part.to
    if ($LASTEXITCODE -ne 0) { throw "The build of $($part.project) failed." }
}
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
$licenses = Get-Content "$root/probe/licenses.txt" -Raw -Encoding utf8
foreach ($file in 'skiasharp.nativeassets.win32/3.119.4/LICENSE.txt', 'skiasharp.nativeassets.win32/3.119.4/THIRD-PARTY-NOTICES.txt',
    'harfbuzzsharp/8.3.1.3/LICENSE.txt', 'avalonia.angle.windows.natives/2.1.27548.20260419/LICENSE', 'microsoft.dotnet.ilcompiler/10.0.16/THIRD-PARTY-NOTICES.TXT') {
    $licenses += "`n===== $file =====`n`n" + (Get-Content "$packages/$file" -Raw -Encoding utf8)
}
Set-Content "$folder/licenses.txt" $licenses -Encoding utf8
Remove-Item "$folder/*.pdb", "$folder/reader/*.pdb" -ErrorAction Ignore
Compress-Archive $folder "$Output/FastProbe.zip" -Force
Get-ChildItem $folder -File -Recurse | Format-Table Name, Length
Get-FileHash "$Output/FastProbe.zip" | Format-List Path, Hash
