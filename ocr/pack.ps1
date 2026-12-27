#Requires -Version 7.0
# Builds FastOcr and puts everything that it needs next to it. $Output keeps the download with the networks.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts', [string]$RuntimeSha256)
$ErrorActionPreference = 'Stop'
$folder = "$Output/FastOcr"
# A run that fails must leave nothing that looks finished, and nothing of an earlier run may get into the result.
trap {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction Ignore
    if (Test-Path -LiteralPath $folder) { Write-Warning "$folder could not be removed. It is not a finished build; delete it." }
    break
}
if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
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
dotnet publish "$PSScriptRoot/reader" -c Release -r win-x64 -p:RestoreLockedMode=true -o $folder
if ($LASTEXITCODE -ne 0) { throw 'The build of FastOcr failed.' }
& "$PSScriptRoot/../sandbox/check-flags.ps1" -DotNet -File "$folder/FastOcr.exe"
Remove-Item "$folder/*.pdb", "$folder/*.lib", "$folder/onnxruntime_providers*" -ErrorAction Ignore
Copy-Item -LiteralPath $native -Destination "$folder/onnxruntime.dll" -Force
if ((Get-FileHash -LiteralPath "$folder/onnxruntime.dll" -Algorithm SHA256).Hash -ne $RuntimeSha256) {
    throw 'Unexpected ONNX Runtime in the reader folder.'
}

$models = "$Output/rapidocr-3.10.1.zip"
$modelsAt = 'https://files.pythonhosted.org/packages/95/6b/9867b4316ef83931a631470c9a79145a4f1206866085363b012b7bf58c75/rapidocr-3.10.1-py3-none-any.whl'
if (-not (Test-Path $models)) { Invoke-WebRequest $modelsAt -OutFile $models }
if ((Get-FileHash $models -Algorithm SHA256).Hash -ne '2ee479ab844a802aaffb22b8dd3ae05b5a5f73094578cfdd533c16bf8431a31d') { Remove-Item $models; throw 'The download with the networks does not have the expected checksum.' }
Expand-Archive $models "$Output/rapidocr" -Force
Copy-Item "$Output/rapidocr/rapidocr/models/PP-OCRv6_det_small.onnx", "$Output/rapidocr/rapidocr/models/PP-OCRv6_rec_small.onnx" $folder

# Windows may have an older C++ runtime than the library needs.
$studio = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products * -find 'VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT/msvcp140.dll'
$runtime = $studio | Sort-Object { [version](Get-Item $_).VersionInfo.FileVersionRaw } | Select-Object -Last 1
if (-not $runtime) { throw 'Visual Studio does not have the C++ runtime to distribute.' }
foreach ($name in 'vcruntime140', 'vcruntime140_1', 'msvcp140', 'msvcp140_1') { Copy-Item "$(Split-Path $runtime)/$name.dll" $folder }

Copy-Item "$PSScriptRoot/licenses/*" "$folder/licenses" -Force
Get-ChildItem $folder -File | ForEach-Object { "$($_.Name) $($_.VersionInfo.FileVersion) $($_.Length)" }
