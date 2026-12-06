# Sourced, not run: the Rust build settings for one .NET runtime identifier, shared by every script that builds Denice's
# Rust programs (eng/build-install-layout.sh, eng/build-browser-helper.sh).
#   rust_target <rid>   sets TARGET (the Rust target), EXE (.exe on Windows), BUILD (the cargo subcommand that builds),
#                       RUSTC_CMD (the command that runs rustc for one program) and GLIBC (the target suffix
#                       cargo-zigbuild reads).
# Linux Rust programs link against glibc 2.17 through cargo-zigbuild (Tim, pkg-2a7c75112d13: "build-with-cargo-zigbuild"),
# so they run on every Linux Denice Runtime's .NET runs on (eng/check-glibc.sh enforces it). `cargo zigbuild` builds; the
# rustc form is the cargo-zigbuild program itself (`cargo-zigbuild rustc`).
# Environment: CARGO (default: cargo).
rust_target() {
  BUILD="build"; RUSTC_CMD="${CARGO:-cargo} rustc"; GLIBC=""
  case "$1" in linux-*) BUILD="zigbuild"; RUSTC_CMD="cargo-zigbuild rustc"; GLIBC=".2.17" ;; esac
  case "$1" in
    osx-arm64)   TARGET=aarch64-apple-darwin;      EXE="" ;;
    osx-x64)     TARGET=x86_64-apple-darwin;       EXE="" ;;
    win-x64)     TARGET=x86_64-pc-windows-msvc;    EXE=".exe" ;;
    win-arm64)   TARGET=aarch64-pc-windows-msvc;   EXE=".exe" ;;
    linux-x64)   TARGET=x86_64-unknown-linux-gnu;  EXE="" ;;
    linux-arm64) TARGET=aarch64-unknown-linux-gnu; EXE="" ;;
    *) echo "rust-target: unknown rid '$1'" >&2; return 2 ;;
  esac
}
