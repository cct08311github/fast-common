#Requires -Version 7.0
# Builds the program folder and the zip file of the probe.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastProbe"
$zip = "$Output/FastProbe.zip"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
# So both are built under other names and get their own as the very last steps: a run that is broken off, with Ctrl+C
# or by being ended, does not come that far. The folder in $staging has the name that it has in the zip file.
$staging = "$folder.part"
$partZip = "$Output/FastProbe.part.zip"
$built = "$staging/FastProbe"
$discard = $folder, $zip, $staging, $partZip
trap {
    Remove-Item -LiteralPath $discard -Recurse -Force -ErrorAction Ignore
    foreach ($left in $discard) {
        if (Test-Path -LiteralPath $left) { Write-Warning "$left could not be removed. It is not a finished build; delete it." }
    }
    break
}
foreach ($old in $discard) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }
& "$PSScriptRoot/../sandbox/own-flags.ps1" -Builds fast_sandbox, without_com
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
cargo build --locked --release -p fast-sandbox -p without-com
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -File "$root/target/release/fast_sandbox.dll"
foreach ($part in @{ project = 'app'; to = $built; program = 'FastProbe.exe' }, @{ project = 'reader'; to = "$built/reader"; program = 'FastProbe.Reader.exe' }) {
    dotnet publish "$root/probe/$($part.project)" -c Release -r win-x64 -p:RestoreLockedMode=true -o $part.to
    if ($LASTEXITCODE -ne 0) { throw "The build of $($part.project) failed." }
    & "$root/sandbox/check-flags.ps1" -DotNet -File "$($part.to)/$($part.program)"
}
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
$licenses = Get-Content -LiteralPath "$root/probe/licenses.txt" -Raw -Encoding utf8
foreach ($file in 'skiasharp.nativeassets.win32/3.119.4/LICENSE.txt', 'skiasharp.nativeassets.win32/3.119.4/THIRD-PARTY-NOTICES.txt',
    'harfbuzzsharp/8.3.1.3/LICENSE.txt', 'avalonia.angle.windows.natives/2.1.27548.20260419/LICENSE', 'microsoft.dotnet.ilcompiler/10.0.16/THIRD-PARTY-NOTICES.TXT') {
    $licenses += "`n===== $file =====`n`n" + (Get-Content -LiteralPath "$packages/$file" -Raw -Encoding utf8)
}
Set-Content -LiteralPath "$built/licenses.txt" $licenses -Encoding utf8
Get-ChildItem -LiteralPath $built, "$built/reader" | Where-Object Name -like '*.pdb' | Remove-Item -ErrorAction Ignore
# -DestinationPath reads [ ] as a pattern even so, and a relative one not rightly once escaped.
$to = [WildcardPattern]::Escape($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($partZip))
Compress-Archive -LiteralPath $built -DestinationPath $to -Force
Rename-Item -LiteralPath $partZip -NewName FastProbe.zip
Move-Item -LiteralPath $built -Destination $folder
# Both are finished now, and stay whatever fails from here on.
$discard = @($staging)
Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction Ignore
if (Test-Path -LiteralPath $staging) { Write-Warning "$staging could not be removed; delete it." }
Get-ChildItem -LiteralPath $folder -File -Recurse | Format-Table Name, Length
Get-FileHash -LiteralPath $zip | Format-List Path, Hash
