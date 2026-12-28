#Requires -Version 7.0
# Stops when the environment can replace what .cargo/config.toml and Cargo.toml say about how the parts in Rust
# are built, or where: with CARGO_TARGET_DIR the scripts would take what an earlier build left in target/release.
# RUSTUP_TOOLCHAIN goes before rust-toolchain.toml. The variables for C and C++ are read by the CMake of
# ocr/build-runtime.ps1 and by the cc crate, also with HOST_ or TARGET_ in front or the name of a target behind.
# The cc crate has settings of its own that start with CRATE_CC_.
# CMake also takes defaults from variables of its own, such as for the toolchain, the generator and the build type, and
# the programs and flags for resources (RC) and assembly (ASM, also of a dialect). ml64 reads ML.
# The settings file of this repository must be there and be read: the build must start in the repository or below it.
# Nor may Cargo have another settings file: one can turn off what [profile.release] says, and the finished files would
# not show it.
# Then the .dll and the static .lib of the names in -Builds are removed from target/release, as only these two kinds
# are taken from there: should the output go elsewhere, the scripts must fail instead of taking the old ones. They are
# removed from target/release/deps too, where a static .lib has a hash in its name: from a file left there Cargo would
# put the old one back without linking again, also after LINK or _LINK_ has changed, which it does not look at. So the
# next build makes them anew. Without -Builds there are only the checks, and nothing is removed.
# No dependency here compiles C or C++ in a build script, and the list in deny.toml lets no such package as cc in.
# Should one be added, its object files in target/release/build have to be removed too.
# A name that is written wrong would remove nothing, so anything but the name of one of the builds here is refused.
param([ValidateSet('fast_sandbox', 'without_com', 'without_windows')][string[]]$Builds)
$ErrorActionPreference = 'Stop'
$set = Get-ChildItem Env: | Where-Object {
    $_.Name -match '^(RUSTFLAGS|CARGO_ENCODED_RUSTFLAGS|CARGO_INCREMENTAL|RUSTC|RUSTC_WRAPPER|RUSTC_WORKSPACE_WRAPPER|RUSTC_BOOTSTRAP|CARGO_(BUILD|TARGET|PROFILE)_.*|RUSTUP_TOOLCHAIN|LINK|_LINK_|CL|_CL_|CMAKE_.*|CRATE_CC_.*|RC|RCFLAGS|ML|ASMFLAGS|ASM([_-].+)?)$' -or
    $_.Name -match '^((HOST|TARGET)_)?(CC|CXX|AR|ARFLAGS|CFLAGS|CXXFLAGS|CPPFLAGS|LDFLAGS|CXXSTDLIB)(_.+)?$'
} | ForEach-Object Name | Sort-Object
if ($set) { throw "Unset $($set -join ', ') first." }

# Cargo reads settings upwards from where it is started, not from where the manifest is, and from its home. Links are
# not followed: these scripts are used on Windows, where Cargo too goes up by the way the starting place is written.
function Get-Full($path) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path) }
$root = Get-Full "$PSScriptRoot/.."
$own = [IO.Path]::Combine($root, '.cargo', 'config.toml')
if (-not (Test-Path -LiteralPath $own)) { throw "$own is not there, so the parts in Rust would be built without their flags." }
$comparison = if ([IO.Path]::DirectorySeparatorChar -eq '\') { 'OrdinalIgnoreCase' } else { 'Ordinal' }
$here = (Get-Location).ProviderPath
# With a separator behind both, so that a folder beside the repository whose name starts alike is not taken for one in it.
# The root of a drive has its separator already.
function Get-Below($path) {
    if ([IO.Path]::EndsInDirectorySeparator($path)) { $path } else { $path + [IO.Path]::DirectorySeparatorChar }
}
if (-not (Get-Below $here).StartsWith((Get-Below $root), [StringComparison]$comparison)) {
    throw "Start the build in $root or below it, so that Cargo reads the settings of this repository."
}
$folders = @(for ($at = $here; $at; $at = [IO.Path]::GetDirectoryName($at)) { [IO.Path]::Combine($at, '.cargo') })
# On Windows Cargo goes by USERPROFILE, which $HOME need not be.
$folders += @(if ($env:CARGO_HOME) { $env:CARGO_HOME } else {
    "$HOME/.cargo"
    if ($env:USERPROFILE) { "$env:USERPROFILE/.cargo" }
}) | ForEach-Object { Get-Full $_ }
$other = @(foreach ($folder in $folders) {
    foreach ($name in 'config.toml', 'config') {
        $file = [IO.Path]::Combine($folder, $name)
        if (-not [string]::Equals($file, $own, $comparison) -and (Test-Path -LiteralPath $file)) { $file }
    }
}) | Select-Object -Unique
if ($other) { throw "Cargo would also read $($other -join ', '). Move these files away, then build again." }

# The host is asked for too: the same version for another one, such as windows-gnu, would build differently. These
# scripts build for x64 Windows alone.
# `rustup override set` goes before rust-toolchain.toml and is no variable of the environment.
# rustup picks the toolchain by the folder it is run in, so rustc is asked where Cargo is going to be started, not in $root.
$pin = "$root/rust-toolchain.toml"
if (-not ((Test-Path -LiteralPath $pin) -and (Get-Content -LiteralPath $pin -Raw) -match '(?m)^channel = "(\d+\.\d+\.\d+)"')) {
    throw "$pin does not name a version."
}
$channel = $Matches[1]
$triple = 'x86_64-pc-windows-msvc'
$said = @(rustc -vV) -join "`n"
if ($LASTEXITCODE -ne 0 -or -not $said.StartsWith("rustc $channel (", [StringComparison]::Ordinal) -or
    $said -cnotmatch "(?m)^host: $triple\r?$") {
    throw "Rust $channel for $triple is needed, but rustc -vV ended with $LASTEXITCODE and said: $said"
}

$release = "$PSScriptRoot/../target/release"
foreach ($name in $Builds) {
    foreach ($kind in 'dll', 'lib') {
        $old = "$release/$name.$kind"
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }
    }
}
if ($Builds -and (Test-Path -LiteralPath "$release/deps")) {
    $names = ($Builds | ForEach-Object { [regex]::Escape($_) }) -join '|'
    Get-ChildItem -LiteralPath "$release/deps" -File | Where-Object Name -match "^($names)(-[0-9a-f]{16})?\.(dll|lib)$" |
        Remove-Item -Force
}
