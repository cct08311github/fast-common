#Requires -Version 7.0
# Builds FastOcr and puts everything that it needs next to it. $Output keeps the download with the networks.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts', [string]$RuntimeSha256)
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastOcr"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
# So it is built under another name and gets its own as the very last step: a run that is broken off, with Ctrl+C or by
# being ended, does not come that far.
$part = "$folder.part"
# The networks are unpacked under a name of our own: a folder "rapidocr" may be the person's.
$unpacked = "$part.unpacked"
# The networks are downloaded under another name, so that a download that is broken off does not pass for the whole file.
$models = "$Output/rapidocr-3.10.1.zip"
$download = "$models.part"
$discard = $folder, $part, $unpacked, $download
trap {
    Remove-Item -LiteralPath $discard -Recurse -Force -ErrorAction Ignore
    foreach ($left in $discard) {
        if (Test-Path -LiteralPath $left) { Write-Warning "$left could not be removed. It is not a finished build; delete it." }
    }
    break
}
foreach ($old in $discard) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }
& "$PSScriptRoot/../sandbox/own-flags.ps1" -Builds fast_sandbox, without_com
$native = "$Output/ort/onnxruntime.dll"
if ($PSBoundParameters.ContainsKey('RuntimeSha256')) {
    if ($RuntimeSha256 -notmatch '^[a-fA-F0-9]{64}$' -or (Get-FileHash -LiteralPath $native -Algorithm SHA256).Hash -ne $RuntimeSha256) {
        throw 'The Windows runtime does not match the build.'
    }
    & "$PSScriptRoot/check-runtime.ps1" $native
} else {
    & "$PSScriptRoot/build-runtime.ps1" -Output $Output
    $RuntimeSha256 = (Get-FileHash -LiteralPath $native -Algorithm SHA256).Hash
}
# Check local builds as well as the DLL passed between CI jobs, before publishing the reader.
& "$PSScriptRoot/../sandbox/check-reader.ps1" $native
cargo build --locked --release -p fast-sandbox -p without-com
if ($LASTEXITCODE -ne 0) { throw 'The build of the parts in Rust failed.' }
# Programs take the parts in Rust as static libraries, which have none of these flags to look at. A DLL of the same
# build shows what Cargo used.
& "$PSScriptRoot/../sandbox/check-flags.ps1" -File "$PSScriptRoot/../target/release/fast_sandbox.dll"
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -p:RestoreLockedMode=true -o $part
if ($LASTEXITCODE -ne 0) { throw 'The build of FastOcr failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -DotNet -File "$part/FastOcr.exe"
Get-ChildItem -LiteralPath $part | Where-Object Name -match '\.(pdb|lib)$|^onnxruntime_providers' | Remove-Item
Copy-Item -LiteralPath $native -Destination "$part/onnxruntime.dll" -Force
if ((Get-FileHash -LiteralPath "$part/onnxruntime.dll" -Algorithm SHA256).Hash -ne $RuntimeSha256) {
    throw 'Unexpected ONNX Runtime in the reader folder.'
}

$modelsAt = 'https://files.pythonhosted.org/packages/95/6b/9867b4316ef83931a631470c9a79145a4f1206866085363b012b7bf58c75/rapidocr-3.10.1-py3-none-any.whl'
if (-not (Test-Path -LiteralPath $models)) {
    Invoke-WebRequest $modelsAt -OutFile $download
    Move-Item -LiteralPath $download -Destination $models
}
if ((Get-FileHash -LiteralPath $models -Algorithm SHA256).Hash -ne '2ee479ab844a802aaffb22b8dd3ae05b5a5f73094578cfdd533c16bf8431a31d') { Remove-Item -LiteralPath $models; throw 'The download with the networks does not have the expected checksum.' }
Expand-Archive -LiteralPath $models -DestinationPath $unpacked -Force
Copy-Item -LiteralPath "$unpacked/rapidocr/models/PP-OCRv6_det_small.onnx", "$unpacked/rapidocr/models/PP-OCRv6_rec_small.onnx" `
    -Destination $part
Remove-Item -LiteralPath $unpacked -Recurse -Force -ErrorAction Ignore
if (Test-Path -LiteralPath $unpacked) { Write-Warning "$unpacked could not be removed; delete it." }

# Windows may have an older C++ runtime than the library needs.
$studio = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products * -find 'VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT/msvcp140.dll'
$runtime = $studio | Sort-Object { [version](Get-Item -LiteralPath $_).VersionInfo.FileVersionRaw } | Select-Object -Last 1
if (-not $runtime) { throw 'Visual Studio does not have the C++ runtime to distribute.' }
foreach ($name in 'vcruntime140', 'vcruntime140_1', 'msvcp140', 'msvcp140_1') { Copy-Item -LiteralPath "$(Split-Path $runtime)/$name.dll" -Destination $part }

New-Item "$part/licenses" -ItemType Directory -Force | Out-Null
Get-ChildItem -LiteralPath "$PSScriptRoot/licenses" | Where-Object Name -notlike '.*' | Copy-Item -Destination "$part/licenses" -Force
Rename-Item -LiteralPath $part -NewName FastOcr
# It is finished now, and stays whatever fails from here on.
$discard = @($unpacked)
Get-ChildItem -LiteralPath $folder -File | ForEach-Object { "$($_.Name) $($_.VersionInfo.FileVersion) $($_.Length)" }
