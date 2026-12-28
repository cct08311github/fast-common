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
    $changes = git -C $Folder -c core.autocrlf=false status --porcelain --untracked-files=all --ignored
    if ($LASTEXITCODE -ne 0 -or $changes) { throw "Need a clean source tree for $Repo." }
}

New-Item -ItemType Directory -Force -Path $root | Out-Null
# Scripts of the build must not leave compiled files in the source trees, which have to be clean for the next build.
$env:PYTHONDONTWRITEBYTECODE = '1'
Get-PinnedSource $source 'microsoft/onnxruntime' 'fab30a46491a40f5e4c968b80e8a59acbbb91b53' # 1.32.0
# Upstream's mp11 FetchContent declaration names a tag but does not check its archive hash.
Get-PinnedSource $mp11 'boostorg/mp11' '0a0b5fb001ce0233ae3a6f99d849c0649e5a7361' # boost-1.82.0
$version = (Get-Content -LiteralPath "$source/VERSION_NUMBER" -Raw).Trim()
$package = ([xml](Get-Content -LiteralPath "$PSScriptRoot/core/Fast.Ocr.Core.csproj" -Raw)).Project.ItemGroup.PackageReference |
    Where-Object { $_.Include -eq 'Microsoft.ML.OnnxRuntime' }
if (-not $package -or $package.Version -ne $version) { throw 'ONNX Runtime and the C# package must be the same version.' }
# What licenses/onnxruntime-NOTICES.txt was taken for: the names and versions in cmake/deps.txt of that source. They
# stay in this script, because CI builds anew when it changes.
$noticed = @'
abseil_cpp 20250814.0
coremltools 9.0
cxxopts 3c73d91c0b04e2b59462f0a741be8c07024c1bc0
date v3.0.1
dlpack 84d107bf416c6bab9ae68ad285876600d230490d
eigen bc3b39870ecb690a623a3f49149a358b95c5781d/eigen-bc3b39870ecb690a623a3f49149a358b95c5781d
flatbuffers v23.5.26
fp16 0a92994d729ff76a58f692d3028ca1b64b145d91
fxdiv 63058eff77e11aa15bf531df5dd34395ec3017c8
google_benchmark v1.9.5
googletest v1.17.0
googlexnnpack 3cf85e705098622d59056dcb8f5f963ea7bb0a00
json v3.11.3
microsoft_gsl v4.2.1
microsoft_wil v1.0.250325.1
mimalloc v2.1.1
mp11 boost-1.82.0
onnx v1.23.2
onnx_tensorrt d5dce67db7c2e64b07e055571f5ec06f7f254de2
protobuf v33.6/protobuf-33.6
protoc_win64 v33.6/protoc-33.6-win64
protoc_win32 v33.6/protoc-33.6-win32
protoc_linux_x64 v33.6/protoc-33.6-linux-x86_64
protoc_linux_x86 v33.6/protoc-33.6-linux-x86_32
protoc_linux_aarch64 v33.6/protoc-33.6-linux-aarch_64
protoc_mac_universal v33.6/protoc-33.6-osx-universal_binary
psimd 072586a71b55b7f8c584153d223e95687148a900
pthreadpool dcc9f28589066af0dbd4555579281230abbf74dd
pybind11 v3.0.2
pytorch_cpuinfo 66ee79c038d70dad9f08705b2c9b3e58f6d8f512
re2 2024-07-02
safeint 3.0.28
tensorboard 373eb09e4c5d2b3cc2493f0949dc4be6b6a45e81
cutlass v4.7.0
deep_gemm 559d79fb6994a58b8a15b4b93bf13ccc16edf247
extensions c24b7bab0c12f53da76d0c31b03b9f0f8ec8f3b4
directx_headers v1.613.1
cudnn_frontend v1.27.0
dawn v20261013.193955
dawn_agility_sdk https://www.nuget.org/api/v2/package/Microsoft.Direct3D.D3D12/1.721.3-preview
kleidiai v1.30.0
kleidiai-qmx 2f10c9a8d32f81ffeeb6d4885a29cc35d2b0da87
cpp_client_telemetry v3.10.309.1
curl curl-8_21_0/curl-8.21.0.tar.xz
mbedtls mbedtls-3.6.7/mbedtls-3.6.7.tar.bz2
'@ -split '\r?\n'
$used = Get-Content -LiteralPath "$source/cmake/deps.txt" | Where-Object { $_ -and -not $_.StartsWith('#') } | ForEach-Object {
    $name, $url, $null = $_ -split ';'
    "$name $($url -replace '^.*/(archive/(refs/tags/)?|releases/download/)|\.zip$|\.tar\.gz$')"
}
$changed = Compare-Object -ReferenceObject $noticed -DifferenceObject $used -CaseSensitive
if ($changed) {
    $changed | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }
    throw 'The parts of ONNX Runtime have changed. Take ThirdPartyNotices.txt of the new source as licenses/onnxruntime-NOTICES.txt, then update the list here.'
}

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
