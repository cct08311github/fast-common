#Requires -Version 7.0
# Build the Windows x64 CPU runtime from the same upstream revision as the managed package.
param([ValidateNotNullOrEmpty()][string]$Output = 'artifacts')
$ErrorActionPreference = 'Stop'
# CI builds the library that is shipped with this script alone, and CMake reads variables of the environment.
& "$PSScriptRoot/../sandbox/own-flags.ps1"
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$source = "$root/ort-src"
$mp11 = "$root/ort-mp11"
$build = "$root/ort-build"
$destination = "$root/ort"
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$studio = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $studio) { throw 'Need the x64 C++ tools for Visual Studio.' }
& "$studio/Common7/Tools/Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation

function Get-PinnedSource([string]$Folder, [string]$Repo, [string]$Revision) {
    if (-not (Test-Path -LiteralPath $Folder)) {
        # An interrupted fetch must not become the source directory on the next build.
        $pending = Join-Path (Split-Path -Parent $Folder) ([IO.Path]::GetRandomFileName())
        # Only clean up a directory we created. A name collision must fail before entering the try block.
        New-Item -ItemType Directory -Path $pending -ErrorAction Stop | Out-Null
        try {
            git init -q $pending
            if ($LASTEXITCODE -ne 0) { throw "Cannot prepare the source folder for $Repo." }
            git -C $pending fetch --depth=1 --no-tags "https://github.com/$Repo.git" $Revision
            if ($LASTEXITCODE -ne 0) { throw "Cannot fetch $Repo." }
            git -C $pending -c core.autocrlf=false checkout --quiet --detach $Revision
            if ($LASTEXITCODE -ne 0) { throw "Cannot check out $Repo." }
            [IO.Directory]::Move($pending, $Folder)
            $pending = $null
        } finally {
            if ($pending) { Remove-Item -LiteralPath $pending -Recurse -Force -ErrorAction Continue }
        }
    }
    if (-not (Test-Path -LiteralPath "$Folder/.git" -PathType Container)) { throw "Expected a checkout of $Repo." }
    $head = git -C $Folder rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -ne $Revision) { throw "Unexpected revision of $Repo." }
    $changes = git -C $Folder -c core.autocrlf=false status --porcelain --untracked-files=all
    if ($LASTEXITCODE -ne 0 -or $changes) { throw "Need a clean source tree for $Repo." }
}

New-Item -ItemType Directory -Force -Path $root | Out-Null
Get-PinnedSource $source 'microsoft/onnxruntime' 'fab30a46491a40f5e4c968b80e8a59acbbb91b53' # 1.32.0
# Upstream's mp11 FetchContent declaration names a tag but does not check its archive hash.
Get-PinnedSource $mp11 'boostorg/mp11' '0a0b5fb001ce0233ae3a6f99d849c0649e5a7361' # boost-1.82.0
$version = (Get-Content -LiteralPath "$source/VERSION_NUMBER" -Raw).Trim()
$package = ([xml](Get-Content -LiteralPath "$PSScriptRoot/core/Fast.Ocr.Core.csproj" -Raw)).Project.ItemGroup.PackageReference |
    Where-Object { $_.Include -eq 'Microsoft.ML.OnnxRuntime' }
if (-not $package -or $package.Version -ne $version) { throw 'ONNX Runtime and the C# package must be the same version.' }

# This DLL has no side-by-side assembly dependencies. The default DLL manifest still requires an activation
# context that Windows refuses in the strict container. Only omit it at link time, never edit a signed binary.
$options = @(
    '-G', 'Ninja', '-DCMAKE_BUILD_TYPE=Release', '-DCMAKE_TLS_VERIFY=ON'
    "-DFETCHCONTENT_SOURCE_DIR_MP11:PATH=$mp11"
    '-Donnxruntime_BUILD_SHARED_LIB=ON', '-Donnxruntime_BUILD_UNIT_TESTS=OFF', '-Donnxruntime_USE_TELEMETRY=OFF'
    # Match the dynamic CRT choices in the upstream Windows build. Protobuf alone defaults to a static CRT.
    '-DONNX_USE_MSVC_STATIC_RUNTIME=OFF', '-Dprotobuf_MSVC_STATIC_RUNTIME=OFF', '-DABSL_MSVC_STATIC_RUNTIME=OFF'
    '-DCMAKE_C_FLAGS_INIT=/guard:cf', '-DCMAKE_CXX_FLAGS_INIT=/guard:cf'
    '-DCMAKE_SHARED_LINKER_FLAGS_INIT=/MANIFEST:NO /guard:cf /DYNAMICBASE /HIGHENTROPYVA /NXCOMPAT'
)
cmake --fresh -S "$source/cmake" -B "$build" @options
if ($LASTEXITCODE -ne 0) { throw 'ONNX Runtime configuration failed.' }
cmake --build "$build" --target onnxruntime --parallel 4
if ($LASTEXITCODE -ne 0) { throw 'ONNX Runtime build failed.' }
& "$PSScriptRoot/check-runtime.ps1" "$build/onnxruntime.dll"
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -LiteralPath "$build/onnxruntime.dll" -Destination "$destination/onnxruntime.dll" -Force
