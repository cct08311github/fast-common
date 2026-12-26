# Build the Windows x64 CPU runtime from the same upstream revision as the managed package.
param([string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
$revision = 'fab30a46491a40f5e4c968b80e8a59acbbb91b53' # Microsoft.ML.OnnxRuntime 1.32.0
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$source = "$root/ort-src"
$build = "$root/ort-build"
$destination = "$root/ort"
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$studio = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $studio) { throw 'Need the x64 C++ tools for Visual Studio.' }
& "$studio/Common7/Tools/Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation

if (-not (Test-Path -LiteralPath "$source/.git")) {
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    git init -q "$source"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot prepare the runtime source folder.' }
    git -C "$source" fetch --depth=1 --no-tags https://github.com/microsoft/onnxruntime.git $revision
    if ($LASTEXITCODE -ne 0) { throw 'Cannot fetch the pinned ONNX Runtime source.' }
    git -C "$source" checkout --quiet --detach $revision
    if ($LASTEXITCODE -ne 0) { throw 'Cannot check out ONNX Runtime.' }
}
$head = git -C "$source" rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -ne $revision) { throw 'Unexpected ONNX Runtime revision.' }
$changes = git -C "$source" status --porcelain --untracked-files=all
if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Need a clean ONNX Runtime source tree.' }
$version = (Get-Content "$source/VERSION_NUMBER" -Raw).Trim()
$package = ([xml](Get-Content "$PSScriptRoot/core/Fast.Ocr.Core.csproj" -Raw)).Project.ItemGroup.PackageReference |
    Where-Object { $_.Include -eq 'Microsoft.ML.OnnxRuntime' }
if (-not $package -or $package.Version -ne $version) { throw 'ONNX Runtime and the C# package must be the same version.' }

# This DLL has no side-by-side assembly dependencies. The default DLL manifest still requires an activation
# context that Windows refuses in the strict container. Only omit it at link time, never edit a signed binary.
$options = @(
    '-G', 'Ninja', '-DCMAKE_BUILD_TYPE=Release', '-DCMAKE_TLS_VERIFY=ON'
    '-Donnxruntime_BUILD_SHARED_LIB=ON', '-Donnxruntime_BUILD_UNIT_TESTS=OFF', '-Donnxruntime_USE_TELEMETRY=OFF'
    '-DCMAKE_C_FLAGS_INIT=/guard:cf', '-DCMAKE_CXX_FLAGS_INIT=/guard:cf'
    '-DCMAKE_SHARED_LINKER_FLAGS_INIT=/MANIFEST:NO /guard:cf /DYNAMICBASE /NXCOMPAT'
)
cmake -S "$source/cmake" -B "$build" @options
if ($LASTEXITCODE -ne 0) { throw 'ONNX Runtime configuration failed.' }
if (-not (Select-String -LiteralPath "$build/build.ninja" -SimpleMatch '/MANIFEST:NO' -Quiet)) {
    throw 'The native build is missing the DLL link option for the strict container.'
}
cmake --build "$build" --target onnxruntime --parallel 4
if ($LASTEXITCODE -ne 0) { throw 'ONNX Runtime build failed.' }
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -LiteralPath "$build/onnxruntime.dll" -Destination "$destination/onnxruntime.dll" -Force
