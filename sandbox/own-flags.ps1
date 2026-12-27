# Stops when the environment can replace what .cargo/config.toml and Cargo.toml say about how the parts in Rust
# are built, or where: with CARGO_TARGET_DIR the scripts would take what an earlier build left in target/release.
# RUSTUP_TOOLCHAIN goes before rust-toolchain.toml.
$ErrorActionPreference = 'Stop'
$set = Get-ChildItem Env: | Where-Object {
    $_.Name -match '^(RUSTFLAGS|CARGO_ENCODED_RUSTFLAGS|RUSTC|RUSTC_WRAPPER|RUSTC_WORKSPACE_WRAPPER|RUSTC_BOOTSTRAP|CARGO_(BUILD|TARGET|PROFILE)_.*|RUSTUP_TOOLCHAIN|LINK|_LINK_|CL|_CL_)$'
} | ForEach-Object Name | Sort-Object
if ($set) { throw "Unset $($set -join ', ') first." }
