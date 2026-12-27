#Requires -Version 7.0
# Builds the program folder and the zip file of the probe.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastProbe"
$zip = "$Output/FastProbe.zip"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
trap {
    Remove-Item -LiteralPath $folder, $zip -Recurse -Force -ErrorAction Ignore
    foreach ($left in $folder, $zip) {
        if (Test-Path -LiteralPath $left) { Write-Warning "$left could not be removed. It is not a finished build; delete it." }
    }
    break
}
foreach ($old in $folder, $zip) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }
& "$PSScriptRoot/../sandbox/own-flags.ps1" -Builds fast_sandbox, without_com
$root = (Resolve-Path "$PSScriptRoot/..").Path
cargo build --locked --release -p fast-sandbox -p without-com
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -File "$root/target/release/fast_sandbox.dll"
foreach ($part in @{ project = 'app'; to = $folder; program = 'FastProbe.exe' }, @{ project = 'reader'; to = "$folder/reader"; program = 'FastProbe.Reader.exe' }) {
    dotnet publish "$root/probe/$($part.project)" -c Release -r win-x64 -p:RestoreLockedMode=true -o $part.to
    if ($LASTEXITCODE -ne 0) { throw "The build of $($part.project) failed." }
    & "$root/sandbox/check-flags.ps1" -DotNet -File "$($part.to)/$($part.program)"
}
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
$licenses = Get-Content "$root/probe/licenses.txt" -Raw -Encoding utf8
foreach ($file in 'skiasharp.nativeassets.win32/3.119.4/LICENSE.txt', 'skiasharp.nativeassets.win32/3.119.4/THIRD-PARTY-NOTICES.txt',
    'harfbuzzsharp/8.3.1.3/LICENSE.txt', 'avalonia.angle.windows.natives/2.1.27548.20260419/LICENSE', 'microsoft.dotnet.ilcompiler/10.0.16/THIRD-PARTY-NOTICES.TXT') {
    $licenses += "`n===== $file =====`n`n" + (Get-Content "$packages/$file" -Raw -Encoding utf8)
}
Set-Content "$folder/licenses.txt" $licenses -Encoding utf8
Remove-Item "$folder/*.pdb", "$folder/reader/*.pdb" -ErrorAction Ignore
Compress-Archive $folder $zip -Force
Get-ChildItem $folder -File -Recurse | Format-Table Name, Length
Get-FileHash $zip | Format-List Path, Hash
