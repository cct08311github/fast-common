# Builds the program folder and the zip file of the probe.
param([string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$folder = "$Output/FastProbe"
cargo build --locked --release -p fast-sandbox -p without-com
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
foreach ($part in @{ project = 'app'; to = $folder }, @{ project = 'reader'; to = "$folder/reader" }) {
    dotnet publish "$root/probe/$($part.project)" -c Release -r win-x64 -o $part.to
    if ($LASTEXITCODE -ne 0) { throw "The build of $($part.project) failed." }
}
Remove-Item "$folder/*.pdb", "$folder/reader/*.pdb" -ErrorAction Ignore
Compress-Archive $folder "$Output/FastProbe.zip" -Force
Get-ChildItem $folder -File -Recurse | Format-Table Name, Length
Get-FileHash "$Output/FastProbe.zip" | Format-List Path, Hash
