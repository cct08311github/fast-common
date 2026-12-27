# Stops when the environment can replace what .cargo/config.toml and Cargo.toml say about how the parts in Rust
# are built, or where: with CARGO_TARGET_DIR the scripts would take what an earlier build left in target/release.
# RUSTUP_TOOLCHAIN goes before rust-toolchain.toml.
# Then the .dll and .lib of the names in -Builds are removed from target/release: a settings file can move the output
# too, and the scripts must then fail instead of taking the old ones. Cargo puts them back with the next build.
param([string[]]$Builds)
$ErrorActionPreference = 'Stop'
$set = Get-ChildItem Env: | Where-Object {
    $_.Name -match '^(RUSTFLAGS|CARGO_ENCODED_RUSTFLAGS|CARGO_INCREMENTAL|RUSTC|RUSTC_WRAPPER|RUSTC_WORKSPACE_WRAPPER|RUSTC_BOOTSTRAP|CARGO_(BUILD|TARGET|PROFILE)_.*|RUSTUP_TOOLCHAIN|LINK|_LINK_|CL|_CL_)$'
} | ForEach-Object Name | Sort-Object
if ($set) { throw "Unset $($set -join ', ') first." }
foreach ($name in $Builds) {
    foreach ($kind in 'dll', 'lib') {
        $old = "$PSScriptRoot/../target/release/$name.$kind"
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }
    }
}
