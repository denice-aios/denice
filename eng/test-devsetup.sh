#!/usr/bin/env bash
# Tests eng/devsetup.sh on this machine's OS (macOS or Linux), without the network and without touching the real home
# folder: a scratch copy of the repository's pin files, a scratch home, and stand-ins for every tool and download.
#   1. check finds each tool where its normal installer puts it, even when it is not on PATH (Tim's Mac: rustup in
#      ~/.cargo/bin, not on PATH), and names what is missing and the steps each gap blocks; exit 0 only when nothing is.
#   2. check reads the pins from the files CI reads: global.json, both rust-toolchain.toml files, eng/dev-tools.json.
#   3. install adds only what is missing, each into its installer's default place (no --install-dir, rustup with
#      --no-modify-path), never edits a profile, skips what is there, and in GitHub Actions publishes PATH.
#   4. Tools that need an administrator are checked only, with the exact command printed.
#   5. run builds the real app (eng/build-install-layout.sh <rid> .private/local/<rid> local) and starts its loader.
#   6. Linux: Zig is checked against its SHA-256 before it is installed; the CEF libraries are checked against
#      eng/install-linux-cef-libraries.sh's own list.
#   7. The installers (dotnet-install.sh, rustup-init.sh) and the cargo tools (their prebuilt programs,
#      eng/install-cargo-tool.sh) come from our copy first, each kept only when it matches its SHA-256: the
#      eng/dev-tools.json pin, or for a tool only we build, the SHA-256 stored beside it.
#   8. install writes the machine's build slots, max(1, physical cores / 4), to the per-user build-slots count file,
#      and names the IDE caveat; in GitHub Actions it writes none (CI builds have no limit).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-devsetup.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-devsetup.sh: ok  $*"; }

case "$(uname -s)" in Darwin) os=osx ;; *) os=linux ;; esac
case "$(uname -m)" in x86_64 | amd64) rid="$os-x64"; zig_arch=x86_64 ;; *) rid="$os-arm64"; zig_arch=aarch64 ;; esac
case "$os" in osx) triple="$zig_arch-apple-darwin" ;; *) triple="$zig_arch-unknown-linux-gnu" ;; esac
mirror=https://github.com/denice-aios/denice/releases/download/ci-mirror

# The scratch repository: devsetup and the real pin files, with a stand-in for the layout build.
fixture="$work/repo"
mkdir -p "$fixture/eng" "$fixture/rust/lints/denice_rules"
cp "$repo/eng/devsetup.sh" "$repo/eng/download-pinned.sh" "$repo/eng/install-cargo-tool.sh" "$repo/eng/install-linux-cef-libraries.sh" \
  "$repo/eng/dev-tools.json" "$fixture/eng/"
cp "$repo/global.json" "$fixture/"
cp "$repo/rust/rust-toolchain.toml" "$fixture/rust/"
cp "$repo/rust/lints/denice_rules/rust-toolchain.toml" "$fixture/rust/lints/denice_rules/"
cat > "$fixture/eng/build-install-layout.sh" <<'EOF'
#!/usr/bin/env bash
echo "$*" > "$CALLS/layout"
case "$1" in osx-*) loader="$2/Denice.app/Contents/MacOS/denice" ;; *) loader="$2/denice" ;; esac
mkdir -p "$(dirname "$loader")"
printf '#!/bin/sh\necho "loader started: $*"\n' > "$loader"
chmod +x "$loader"
EOF
chmod +x "$fixture/eng/build-install-layout.sh"
pin() { sed -n "s/^[[:space:]]*\"$1\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$fixture/eng/dev-tools.json"; }
dotnet_pin="$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' "$repo/global.json")"
product_channel="$(sed -n 's/^channel *= *"\(.*\)"/\1/p' "$repo/rust/rust-toolchain.toml")"
rules_channel="$(sed -n 's/^channel *= *"\(.*\)"/\1/p' "$repo/rust/lints/denice_rules/rust-toolchain.toml")"

# Only these system programs are on PATH; every developer tool is a stand-in below.
base="$work/base"
mkdir -p "$base"
for tool in bash sh sed awk grep dirname uname sort wc tr head tail sleep mktemp rm mkdir mv cp cut cat ls chmod tar xz gzip sha256sum shasum find; do
  if command -v "$tool" > /dev/null; then ln -s "$(command -v "$tool")" "$base/$tool"; fi
done
calls="$work/calls"
tools="$work/tools"   # stand-ins for system packages, put on PATH per test
stub() { # stub <path> <body>: a shell program
  mkdir -p "$(dirname "$1")"
  printf '#!/bin/sh\n%s\n' "$2" > "$1"
  chmod +x "$1"
}

# A .NET whose SDK folder decides whether it resolves global.json.
dotnet_stub() { # dotnet_stub <dir> <sdk-version>
  stub "$1/dotnet" '[ "$1" = --version ] || exit 3
pin=$(sed -n "s/.*\"version\": *\"\([^\"]*\)\".*/\1/p" global.json)
if [ -d "$(dirname "$0")/sdk/$pin" ]; then echo "$pin"; else echo "A compatible .NET SDK was not found." >&2; exit 145; fi'
  mkdir -p "$1/sdk/$2"
}
# rustup and cargo as rustup-init installs them, keeping toolchains in ~/.rustup/state/<channel>.
rust_stubs() { # rust_stubs <dir>
  stub "$1/rustup" 'state="$HOME/.rustup/state"
case "$1 $2" in
  "toolchain list") for c in $(ls "$state" 2> /dev/null); do echo "$c-test-triple"; done ;;
  "component list") cat "$state/$5/components" ;;
  "target list") cat "$state/$5/targets" ;;
  "toolchain install")
    channel=$(sed -n "s/^channel *= *\"\(.*\)\"/\1/p" rust-toolchain.toml)
    echo "toolchain install $channel in $PWD" >> "$CALLS/rustup"
    mkdir -p "$state/$channel"
    awk "/^components/" rust-toolchain.toml | grep -o "\"[^\"]*\"" | tr -d "\"" | sed "s/-preview\$//; s/\$/-test-triple/" > "$state/$channel/components"
    awk "/^targets/,/\]/" rust-toolchain.toml | grep -o "\"[^\"]*\"" | tr -d "\"" > "$state/$channel/targets" ;;
  *) exit 3 ;;
esac'
  stub "$1/cargo" 'echo "cargo $*" >> "$CALLS/cargo"; exit 3'
}
# Every program of the Xcode Command Line Tools (macOS) or the system packages (Linux) devsetup checks for.
system_tools() {
  stub "$tools/git" 'exit 0'
  stub "$tools/python3" 'exit 0'
  stub "$tools/cc" 'exit 0'
  stub "$tools/jq" 'exit 0'
  stub "$tools/xcode-select" '[ "$1" = -p ] && echo /Library/Developer/CommandLineTools'
  stub "$tools/dpkg-query" 'echo installed'
}
# The downloads: Zig, and our copies of the installers and the cargo tools (the files in $FAKES/mirror; a missing one
# is HTTP 404), each recording its address.
downloads() {
  stub "$tools/curl" 'url= out= write=
while [ $# -gt 0 ]; do case "$1" in -o) out=$2; shift 2 ;; -w) write=$2; shift 2 ;; https://*) url=$1; shift ;; *) shift ;; esac; done
echo "$url" >> "$CALLS/curl"
case "$url" in
  https://ziglang.org/*) cp "$FAKES/zig.tar.xz" "$out" ;;
  "$MIRROR"/*)
    file="$FAKES/mirror/${url##*/}"
    if [ -n "$write" ]; then if [ -f "$file" ]; then echo 200; else echo 404; fi; exit 0; fi
    [ -f "$file" ] || exit 22
    if [ -n "$out" ]; then cp "$file" "$out"; else cat "$file"; fi ;;
  *) exit 22 ;;
esac'
}
fakes="$work/fakes"
mkdir -p "$fakes"
cat > "$fakes/dotnet-install.sh" <<EOF
echo "dotnet-install.sh \$*" >> "\$CALLS/installers"
dir="\$HOME/.dotnet"
mkdir -p "\$dir/sdk/$dotnet_pin"
cp "$work/dotnet-stub" "\$dir/dotnet"
EOF
dotnet_stub "$work/dotnet-template" "$dotnet_pin"
cp "$work/dotnet-template/dotnet" "$work/dotnet-stub"
rust_stubs "$fakes/cargo-bin"
cat > "$fakes/rustup-init.sh" <<EOF
echo "rustup-init \$*" >> "\$CALLS/installers"
mkdir -p "\$HOME/.cargo/bin"
cp "$fakes/cargo-bin/rustup" "$fakes/cargo-bin/cargo" "\$HOME/.cargo/bin/"
EOF
# Linux: a stand-in Zig download, and the fixture's pin set to its SHA-256 (test 10 checks a mismatch is refused).
if [ "$os" = linux ]; then
  mkdir -p "$work/zig-src/zig-$zig_arch-linux-$(pin zig)"
  stub "$work/zig-src/zig-$zig_arch-linux-$(pin zig)/zig" "echo $(pin zig)"
  tar -cJf "$fakes/zig.tar.xz" -C "$work/zig-src" "zig-$zig_arch-linux-$(pin zig)"
  sum="$(sha256sum "$fakes/zig.tar.xz" | cut -d' ' -f1)"
  sed -i "s/\"zig-$zig_arch-linux-sha256\": \"[^\"]*\"/\"zig-$zig_arch-linux-sha256\": \"$sum\"/" "$fixture/eng/dev-tools.json"
fi

# The cargo tools: a stand-in program per tool in an archive laid out as its project's, as our copy, with the fixture's
# pin for this machine set to its SHA-256.
sha256() { if command -v sha256sum > /dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }
cargo_tools="cargo-llvm-cov cargo-nextest cargo-dylint dylint-link"
if [ "$os" = linux ]; then cargo_tools="$cargo_tools cargo-zigbuild"; fi
mkdir -p "$fakes/mirror"
for tool in $cargo_tools; do
  ext=tar.gz
  if [ "$tool" = cargo-zigbuild ]; then ext=tar.xz; fi
  mkdir -p "$work/tool-src/$tool-$triple"
  stub "$work/tool-src/$tool-$triple/$tool" "echo $tool"
  copy="$tool-$(pin "$tool")-$triple.$ext"
  if [ "$ext" = tar.xz ]; then tar -cJf "$fakes/mirror/$copy" -C "$work/tool-src" "$tool-$triple"; else tar -czf "$fakes/mirror/$copy" -C "$work/tool-src" "$tool-$triple"; fi
  sum="$(sha256 "$fakes/mirror/$copy")"
  if grep -q "\"$tool-$triple-sha256\"" "$fixture/eng/dev-tools.json"; then
    sed -i.bak "s/\"$tool-$triple-sha256\": \"[^\"]*\"/\"$tool-$triple-sha256\": \"$sum\"/" "$fixture/eng/dev-tools.json"
  else
    sed -i.bak "s/^  \"$tool\": \"\([^\"]*\)\",/&\n  \"$tool-$triple-sha256\": \"$sum\",/" "$fixture/eng/dev-tools.json"
  fi
  grep -q "\"$tool-$triple-sha256\": \"$sum\"" "$fixture/eng/dev-tools.json" || fail "the fixture's $tool pin was not set"
done
# The installers as our copies (named as eng/download-pinned.sh --tool-plan names them), with the fixture's pins set to
# their SHA-256.
installer_copies=""
while read -r copy _ original; do
  case "$original" in
    */dotnet-install.sh) file=dotnet-install.sh ;;
    */rustup-init.sh) file=rustup-init.sh ;;
    *) continue ;;
  esac
  cp "$fakes/$file" "$fakes/mirror/$copy"
  sum="$(sha256 "$fakes/mirror/$copy")"
  sed -i.bak "s/\"$file-sha256\": \"[^\"]*\"/\"$file-sha256\": \"$sum\"/" "$fixture/eng/dev-tools.json"
  grep -q "\"$file-sha256\": \"$sum\"" "$fixture/eng/dev-tools.json" || fail "the fixture's $file pin was not set"
  installer_copies="$installer_copies $copy"
done < <(bash "$fixture/eng/download-pinned.sh" --tool-plan)
[ "$(wc -w <<< "$installer_copies")" -eq 2 ] || fail "--tool-plan does not name both installers: $installer_copies"

# A clean machine for each test: an empty home, no tools, no records.
fresh() {
  rm -rf "$work/home" "$tools" "$calls"
  mkdir -p "$work/home" "$tools" "$calls"
  export HOME="$work/home" CALLS="$calls" FAKES="$fakes" MIRROR="$mirror" PATH="$tools:$base" CORES=8
  unset CARGO_HOME RUSTUP_HOME XDG_DATA_HOME XDG_STATE_HOME GITHUB_PATH GITHUB_ACTIONS
  # The machine's system folders (/usr/local/share/dotnet and the Linux packages' folders) are an empty folder unless a
  # case gives its own, so the host's installs never leak into a case.
  mkdir -p "$work/empty-system"; export DENICE_DEVSETUP_SYSTEM_ROOT="$work/empty-system"
  # The machine's physical cores ($CORES), as macOS's sysctl and Linux's lscpu (one line per logical CPU) report them.
  stub "$tools/sysctl" '[ "$*" = "-n hw.physicalcpu" ] || exit 3; echo "$CORES"'
  stub "$tools/lscpu" '[ "$*" = "-p=Core,Socket" ] || exit 3
echo "# The following is the parsable format"
i=0; while [ "$i" -lt "$CORES" ]; do echo "$i,0"; echo "$i,0"; i=$((i + 1)); done'
}
devsetup() { "$fixture/eng/devsetup.sh" "$@"; }
everything() { # every tool installed in its default place
  system_tools
  dotnet_stub "$HOME/.dotnet" "$dotnet_pin"
  mkdir -p "$HOME/.cargo/bin"
  cp "$fakes/cargo-bin/rustup" "$fakes/cargo-bin/cargo" "$HOME/.cargo/bin/"
  ( cd "$fixture/rust" && "$HOME/.cargo/bin/rustup" toolchain install )
  ( cd "$fixture/rust/lints/denice_rules" && "$HOME/.cargo/bin/rustup" toolchain install )
  local tool
  for tool in cargo-llvm-cov cargo-nextest cargo-dylint dylint-link cargo-zigbuild; do
    stub "$HOME/.cargo/bin/$tool" "echo $tool"
    echo "$tool $(pin "$tool")" >> "$HOME/.cargo/.denice-cargo-tools"
  done
  if [ "$os" = linux ]; then
    stub "$HOME/.local/share/denice-dev/zig/$(pin zig)/zig" "echo $(pin zig)"
  fi
  rm -f "$calls"/*
}
line() { grep -E "^  $1 " <<< "$2" || fail "no line for $1 in: $2"; }

# 1. A machine with nothing: everything missing, the build blocked, the administrator commands printed.
fresh
if out="$(devsetup check)"; then fail "check passed on an empty machine: $out"; fi
line '\.NET SDK' "$out" | grep -q "MISSING .*no .NET SDK $dotnet_pin (global.json)" || fail ".NET is not reported missing: $out"
line 'rustup' "$out" | grep -q MISSING || fail "rustup is not reported missing: $out"
grep -q "blocks: build app" <<< "$out" || fail "the .NET gap does not name the steps it blocks: $out"
grep -q "^Blocked: build (dotnet build)" <<< "$out" || fail "the build is not reported blocked: $out"
if [ "$os" = osx ]; then
  grep -q "^  xcode-select --install$" <<< "$out" || fail "the Xcode command is not printed: $out"
else
  grep -q "^  sudo apt-get install git$" <<< "$out" || fail "the git command is not printed: $out"
  grep -q "^  sudo bash eng/install-linux-cef-libraries.sh$" <<< "$out" || fail "the CEF libraries command is not printed: $out"
fi
ok "an empty machine: every tool missing, the steps each blocks, the administrator commands printed, exit 1"

# 2. Tim's Mac: every tool where its installer put it, rustup not on PATH. Found, and nothing missing.
fresh
everything
out="$(devsetup check)" || fail "check failed with every tool installed: $out"
line 'rustup' "$out" | grep -q "ok .*$HOME/.cargo/bin (not on your PATH; devsetup uses it directly)" \
  || fail "rustup in ~/.cargo/bin is not found off PATH: $out"
line '\.NET SDK' "$out" | grep -q "ok .*$dotnet_pin  $HOME/.dotnet" || fail ".NET in ~/.dotnet is not found: $out"
line 'Rust \(product\)' "$out" | grep -q "ok .*$product_channel  (3 components, 6 targets)" \
  || fail "the product toolchain is not read from rust/rust-toolchain.toml: $out"
line 'Rust \(custom rules\)' "$out" | grep -q "ok .*$rules_channel" || fail "the rules toolchain is not found: $out"
line 'cargo-llvm-cov' "$out" | grep -q "ok .*$(pin cargo-llvm-cov)" || fail "cargo-llvm-cov is not read from eng/dev-tools.json: $out"
grep -q "^Ready:   real app" <<< "$out" || fail "the real app is not ready: $out"
[ ! -e "$calls/installers" ] && [ ! -e "$calls/curl" ] || fail "check installed something"
ok "every tool in its default place (rustup off PATH) is found; pins from global.json, rust-toolchain.toml, dev-tools.json"

# 3. The SDK search: a dotnet on PATH without the pinned SDK is passed over for the package's default folder.
fresh
everything
rm -rf "$HOME/.dotnet"
dotnet_stub "$tools" 9.0.100
export DENICE_DEVSETUP_SYSTEM_ROOT="$work/system"
dotnet_stub "$work/system/usr/local/share/dotnet" "$dotnet_pin"
out="$(devsetup check)" || fail "check failed with the SDK in /usr/local/share/dotnet: $out"
line '\.NET SDK' "$out" | grep -q "ok .*$work/system/usr/local/share/dotnet" || fail "the package's dotnet is not found: $out"
ok "a dotnet on PATH without the pinned SDK is passed over for /usr/local/share/dotnet, which has it"

# 4. What is wrong is named: a missing target, a cargo tool at another version.
fresh
everything
grep -v '^x86_64-pc-windows-msvc$' "$HOME/.rustup/state/$product_channel/targets" > "$work/targets"
mv "$work/targets" "$HOME/.rustup/state/$product_channel/targets"
sed -i.bak "s/^cargo-dylint [^ ]*/cargo-dylint 0.0.1/" "$HOME/.cargo/.denice-cargo-tools"
if out="$(devsetup check)"; then fail "check passed with a target missing: $out"; fi
line 'Rust \(product\)' "$out" | grep -q "MISSING .*$product_channel lacks: x86_64-pc-windows-msvc" || fail "the missing target is not named: $out"
line 'cargo-dylint' "$out" | grep -q "MISSING .*0.0.1, pinned $(pin cargo-dylint) (eng/dev-tools.json)" \
  || fail "the wrong cargo-dylint version is not named: $out"
grep -q "^Blocked: real app" <<< "$out" || fail "a missing target does not block the real app: $out"
grep -q "^Ready:   build" <<< "$out" || fail "a Rust gap blocks the .NET build: $out"
ok "a missing target and a cargo tool at another version are named, and block only their steps"

# 5. install from nothing: each installer at its default place, nothing on a profile, then everything is there.
fresh
system_tools
downloads
out="$(DENICE_DOWNLOAD_PAUSE=0 devsetup install)" || fail "install failed: $out"
grep -qx "dotnet-install.sh --jsonfile $fixture/global.json" "$calls/installers" \
  || fail "dotnet-install.sh is not run with only --jsonfile global.json: $(cat "$calls/installers")"
grep -qx "rustup-init -y --no-modify-path --default-toolchain none" "$calls/installers" \
  || fail "rustup-init is not run with --no-modify-path: $(cat "$calls/installers")"
[ "$(cat "$calls/rustup")" = "toolchain install $product_channel in $fixture/rust
toolchain install $rules_channel in $fixture/rust/lints/denice_rules" ] || fail "the toolchains are installed as $(cat "$calls/rustup")"
[ ! -e "$calls/cargo" ] || fail "a cargo tool was compiled: $(cat "$calls/cargo")"
for copy in $installer_copies; do
  grep -qx "$mirror/$copy" "$calls/curl" || fail "$copy is not downloaded from our copy: $(cat "$calls/curl")"
done
for tool in $cargo_tools; do
  ext=tar.gz
  if [ "$tool" = cargo-zigbuild ]; then ext=tar.xz; fi
  grep -qx "$mirror/$tool-$(pin "$tool")-$triple.$ext" "$calls/curl" || fail "$tool is not downloaded from our copy: $(cat "$calls/curl")"
  [ "$("$HOME/.cargo/bin/$tool")" = "$tool" ] || fail "$tool is not the program from its archive"
  grep -qx "$tool $(pin "$tool")" "$HOME/.cargo/.denice-cargo-tools" || fail "$tool $(pin "$tool") is not recorded"
done
if ls -A "$HOME" | grep -qE '^\.(profile|bashrc|bash_profile|bash_login|zshrc|zshenv|zprofile)$'; then
  fail "install wrote a profile: $(ls -A "$HOME")"
fi
out="$(devsetup check)" || fail "check failed after install: $out"
ok "install adds .NET and rustup (pinned installers, our copy), both toolchains and the cargo tools (prebuilt, our copy) at their pins, with no profile edits"

# 5b. A cargo tool whose archive does not match its pin is refused; one with no pin (only we build it) is checked
# against the SHA-256 stored beside our copy, and is reported plainly when no copy is stored.
fresh
everything
downloads
rm "$HOME/.cargo/bin/cargo-dylint"
cp "$fakes/mirror/cargo-dylint-$(pin cargo-dylint)-$triple.tar.gz" "$work/dylint.tar.gz"
printf 'changed' >> "$fakes/mirror/cargo-dylint-$(pin cargo-dylint)-$triple.tar.gz"
if out="$(DENICE_DOWNLOAD_PAUSE=0 devsetup install rust-checks 2>&1)"; then fail "a cargo-dylint that does not match its pin was installed: $out"; fi
[ ! -e "$HOME/.cargo/bin/cargo-dylint" ] || fail "the unverified cargo-dylint was installed"
cp "$work/dylint.tar.gz" "$fakes/mirror/cargo-dylint-$(pin cargo-dylint)-$triple.tar.gz"
cp "$fixture/eng/dev-tools.json" "$work/dev-tools.json"
sed -i.bak "/\"cargo-dylint-$triple-sha256\"/d" "$fixture/eng/dev-tools.json"
ours="$(bash "$fixture/eng/install-cargo-tool.sh" --plan | awk -v t=cargo-dylint -v x="$triple" '$1 == t && $2 == x { print $4 }')"
case "$ours" in *-denice-build*.tar.gz) ;; *) fail "the plan does not name our own cargo-dylint build: $ours" ;; esac
if out="$(DENICE_DOWNLOAD_PAUSE=0 devsetup install rust-checks 2>&1)"; then fail "install passed with no copy of our cargo-dylint stored: $out"; fi
grep -q "ours is not stored yet ($ours" <<< "$out" || fail "the missing copy of our cargo-dylint is not named: $out"
cp "$work/dylint.tar.gz" "$fakes/mirror/$ours"
sha256 "$fakes/mirror/$ours" > "$fakes/mirror/$ours.sha256"
out="$(DENICE_DOWNLOAD_PAUSE=0 devsetup install rust-checks 2>&1)" || fail "our stored cargo-dylint was not installed: $out"
[ "$("$HOME/.cargo/bin/cargo-dylint")" = cargo-dylint ] || fail "our cargo-dylint is not the program from its archive"
cp "$work/dev-tools.json" "$fixture/eng/dev-tools.json"
ok "a cargo tool is installed only when it matches its pin, or (built only by us) the SHA-256 stored beside our copy"

# 6. install again: nothing missing, nothing run.
rm -f "$calls"/*
out="$(devsetup install)" || fail "a second install failed: $out"
grep -q "devsetup: .NET SDK already installed, skipped" <<< "$out" || fail "the second install did not skip .NET: $out"
[ -z "$(ls "$calls")" ] || fail "the second install ran $(cat "$calls"/*)"
ok "install skips what is already there"

# 7. In GitHub Actions, install of one group publishes the tools' folders for the later steps.
export GITHUB_PATH="$work/github-path"
: > "$GITHUB_PATH"
out="$(devsetup install rust)" || fail "install rust failed: $out"
grep -qx "$HOME/.cargo/bin" "$GITHUB_PATH" || fail "\$GITHUB_PATH does not get ~/.cargo/bin: $(cat "$GITHUB_PATH")"
if grep -q '\.NET SDK' <<< "$out"; then fail "install rust reported .NET: $out"; fi
unset GITHUB_PATH
ok "install rust handles only Rust, and puts ~/.cargo/bin on \$GITHUB_PATH"

# 8. Administrator tools are checked, never installed.
fresh
everything
if [ "$os" = osx ]; then rm "$tools/xcode-select" "$tools/cc"; missing_label='C linker'; else rm "$tools/cc"; missing_label='C linker'; fi
if out="$(devsetup install)"; then fail "install passed without a C linker: $out"; fi
line "$missing_label" "$out" | grep -q 'MISSING (admin)' || fail "the C linker is not reported as an administrator install: $out"
ok "an administrator tool (the C linker) is reported with its command and never installed"

# 9. run: blocked when the real app cannot be built; else the real app is built as a local build and its loader started.
fresh
if out="$(devsetup run gui 2>&1)"; then fail "run went ahead on an empty machine: $out"; fi
grep -q "Not ready to run" <<< "$out" || fail "run does not say it is not ready: $out"
[ ! -e "$calls/layout" ] || fail "run built on an empty machine"
fresh
everything
out="$(devsetup run gui --flag)" || fail "run failed: $out"
[ "$(cat "$calls/layout")" = "$rid $fixture/.private/local/$rid local" ] || fail "the layout is built as $(cat "$calls/layout")"
grep -qx "loader started: gui --flag" <<< "$out" || fail "the loader is not started with the arguments: $out"
ok "run builds the real app ($rid, .private/local/$rid, channel local) and starts its loader with the arguments"

# 10. Build slots: install writes max(1, physical cores / 4) for every checkout of this machine; never in GitHub Actions.
fresh
everything
slots_file="$HOME/.local/state/denice/build-slots/count"
out="$(CORES=24 devsetup install)" || fail "install failed: $out"
[ "$(cat "$slots_file")" = 6 ] || fail "24 physical cores did not give 6 build slots: $(cat "$slots_file" 2>&1)"
grep -q "^Build slots: at most 6 .NET build(s) at once" <<< "$out" || fail "install does not report the build slots: $out"
grep -q "An IDE that keeps its build process alive" <<< "$out" || fail "install does not name the IDE caveat: $out"
out="$(CORES=3 devsetup install)" || fail "install failed: $out"
[ "$(cat "$slots_file")" = 1 ] || fail "3 physical cores did not give 1 build slot: $(cat "$slots_file")"
rm "$slots_file"
out="$(GITHUB_ACTIONS=true devsetup install)" || fail "install failed in GitHub Actions: $out"
[ ! -e "$slots_file" ] || fail "install wrote build slots in GitHub Actions"
if grep -q "Build slots" <<< "$out"; then fail "install reported build slots in GitHub Actions: $out"; fi
export XDG_STATE_HOME="$work/state"
out="$(devsetup install)" || fail "install failed: $out"
[ "$(cat "$XDG_STATE_HOME/denice/build-slots/count")" = 2 ] || fail "\$XDG_STATE_HOME is not honoured for the build slots"
ok "install writes max(1, physical cores / 4) build slots to the per-user count file, with the IDE caveat; none in GitHub Actions"

if [ "$os" = linux ]; then
  # 11. Zig: the download must match eng/dev-tools.json's SHA-256 for this processor.
  fresh
  everything
  rm -rf "$HOME/.local/share/denice-dev"
  downloads
  out="$(DENICE_DOWNLOAD_PAUSE=0 devsetup install zig)" || fail "a verified Zig was not installed: $out"
  line 'Zig' "$out" | grep -q "ok .*$HOME/.local/share/denice-dev/zig/$(pin zig)" || fail "Zig is not in its folder: $out"
  zig_file="zig-$zig_arch-linux-$(pin zig).tar.xz"
  [ "$(grep -F "$zig_file" "$calls/curl" | head -2 | tr '\n' ' ')" = \
    "https://github.com/denice-aios/denice/releases/download/ci-mirror/$zig_file https://ziglang.org/download/$(pin zig)/$zig_file " ] \
    || fail "Zig is not asked of our copy first, then ziglang.org: $(cat "$calls/curl")"
  rm -rf "$HOME/.local/share/denice-dev"
  cp "$fixture/eng/dev-tools.json" "$work/dev-tools.json"
  cp "$repo/eng/dev-tools.json" "$fixture/eng/dev-tools.json"
  if out="$(DENICE_DOWNLOAD_PAUSE=0 devsetup install zig 2>&1)"; then fail "a Zig download that does not match its SHA-256 was installed: $out"; fi
  [ ! -e "$HOME/.local/share/denice-dev/zig/$(pin zig)" ] || fail "the unverified Zig was unpacked"
  cp "$work/dev-tools.json" "$fixture/eng/dev-tools.json"
  ok "Zig comes from our copy, else ziglang.org, and is installed only when it matches eng/dev-tools.json's SHA-256"

  # 12. The CEF libraries: each package of eng/install-linux-cef-libraries.sh --list is asked of dpkg.
  fresh
  everything
  stub "$tools/dpkg-query" '[ "$3" = libnss3 ] && exit 1; echo installed'
  if out="$(devsetup check)"; then fail "check passed with libnss3 missing: $out"; fi
  line 'CEF system libraries' "$out" | grep -q "MISSING (admin) *missing: libnss3$" || fail "the missing CEF library is not named: $out"
  grep -q "^Blocked: desktop" <<< "$out" || fail "a missing CEF library does not block the desktop: $out"
  ok "the CEF libraries are checked against eng/install-linux-cef-libraries.sh's own list"
fi
echo "test-devsetup.sh: PASS"
