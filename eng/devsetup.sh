#!/usr/bin/env bash
# Denice's developer setup for macOS and Linux (eng/devsetup.ps1 is the Windows one). Tim: "I'm okay with 2 setup
# scripts."
#
#   eng/devsetup.sh [check]                 what is here, what is missing, and which step each gap blocks (the default;
#                                           changes nothing). Exit 0 only when nothing is missing.
#   eng/devsetup.sh install [group ...]     adds only what is missing; groups: dotnet, rust (rustup and the product's
#                                           toolchain: what a build needs), rust-checks (the custom rules' nightly and
#                                           the cargo tools: what eng/rust-checks.sh needs), zig (Linux); default all.
#                                           Also writes this machine's build slots (below), except in GitHub Actions.
#                                           Then checks again and exits 1 if anything is still missing.
#   eng/devsetup.sh run [args ...]          builds the real app, unsigned, and starts it with the args, e.g. `run gui`:
#                                           eng/build-install-layout.sh builds both halves (the Rust loader and host,
#                                           Denice Runtime) with one version stamp, channel `local`, into
#                                           .private/local/<rid>; then the loader starts the host, which loads .NET
#                                           into its own address space. A local build keeps its versions beside its own
#                                           app and never checks for updates.
#
# Where things go: each tool where its normal official installer puts it by default (Tim: "it should probably do
# whatever the default for that install would normally do"), and with no administrator rights:
#   .NET SDK   Microsoft's dotnet-install.sh --jsonfile global.json, into its default ~/.dotnet
#   Rust       rustup-init with --no-modify-path, into rustup's default ~/.cargo and ~/.rustup ($CARGO_HOME and
#              $RUSTUP_HOME when set, as rustup itself honours them); the toolchains are rustup's own
#              `rustup toolchain install` in each pinned folder; the cargo tools are their projects' prebuilt programs
#              at the pins, SHA-256 checked, into ~/.cargo/bin (eng/install-cargo-tool.sh)
#   Zig        (Linux layouts only; Zig has no installer) ${XDG_DATA_HOME:-~/.local/share}/denice-dev/zig/<version>,
#              after its SHA-256 check
# The same default places are searched, so a normal install is found even when it is not on PATH. devsetup never edits
# shell profiles, PATH files or .env (Tim: "Deliverables must not require users to edit .env settings."): what it finds
# goes on PATH for its own child processes only, and, in GitHub Actions, into $GITHUB_PATH for the job's later steps.
# Tools that need an administrator (Xcode Command Line Tools, Linux system packages) are checked only; devsetup prints
# the exact command.
#
# The pins, each in ONE file that CI reads too (CI installs through this script):
#   global.json                                  the .NET SDK
#   rust/rust-toolchain.toml                     the product's Rust, its components and targets
#   rust/lints/denice_rules/rust-toolchain.toml  the custom rules' nightly
#   eng/dev-tools.json                           the cargo tools and Zig (with each download's SHA-256)
#
# Build slots (eng/build-slots/build-slots.targets): at most N .NET builds run at once on this machine, N =
# max(1, physical cores / 4), in ${XDG_STATE_HOME:-~/.local/state}/denice/build-slots/count, which every checkout and
# worktree of the repository reads. install writes it; CI never gets one (no count file means no limit).
#
# Test-only environment override (not for users): DENICE_DEVSETUP_SYSTEM_ROOT stands in for / when the fixed system
# folders (/usr/local/share/dotnet, /usr/share/dotnet, /usr/lib/dotnet) are searched (eng/test-devsetup.sh).
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SYSTEM_ROOT="${DENICE_DEVSETUP_SYSTEM_ROOT:-}"
CARGO_HOME_DIR="${CARGO_HOME:-$HOME/.cargo}"
ZIG_HOME="${XDG_DATA_HOME:-$HOME/.local/share}/denice-dev/zig"
PRODUCT_TOOLCHAIN="$REPO_ROOT/rust/rust-toolchain.toml"
RULES_TOOLCHAIN="$REPO_ROOT/rust/lints/denice_rules/rust-toolchain.toml"
DEV_TOOLS="$REPO_ROOT/eng/dev-tools.json"

die() { echo "devsetup.sh: $*" >&2; exit 2; }

case "$(uname -s)" in
  Darwin) OS=osx ;;
  Linux) OS=linux ;;
  *) die "this script is for macOS and Linux; on Windows run eng\\devsetup.ps1" ;;
esac
case "$(uname -m)" in
  x86_64 | amd64) ARCH=x64; ZIG_ARCH=x86_64 ;;
  arm64 | aarch64) ARCH=arm64; ZIG_ARCH=aarch64 ;;
  *) die "unsupported processor $(uname -m)" ;;
esac
RID="$OS-$ARCH"
case "$OS" in osx) TRIPLE="$ZIG_ARCH-apple-darwin" ;; linux) TRIPLE="$ZIG_ARCH-unknown-linux-gnu" ;; esac

# ---- The pin files ------------------------------------------------------------------------------------------------

# A value of eng/dev-tools.json, a flat object of "name": "value" lines.
pin() {
  local value
  value="$(sed -n "s/^[[:space:]]*\"$1\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$DEV_TOOLS")"
  [ -n "$value" ] || die "eng/dev-tools.json has no \"$1\""
  printf '%s\n' "$value"
}

# A string value of a rust-toolchain.toml.
toml_value() { sed -n "s/^$2[[:space:]]*=[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$1"; }

# Each string of a rust-toolchain.toml array, one per line (the array may span lines).
toml_list() {
  awk -v key="$2" '
    $0 ~ "^" key "[ \t]*=" { inside = 1; sub(/^[^=]*=/, "") }
    inside {
      line = $0
      while (match(line, /"[^"]*"/)) { print substr(line, RSTART + 1, RLENGTH - 2); line = substr(line, RSTART + RLENGTH) }
      if ($0 ~ /\]/) inside = 0
    }' "$1"
}

DOTNET_PIN="$(sed -n 's/^[[:space:]]*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$REPO_ROOT/global.json")"

# ---- Finding tools in their default places ------------------------------------------------------------------------

DOTNET_DIR=""
CARGO_BIN=""
ZIG_DIR=""

# The folder of a command on PATH; nothing when it is not on PATH.
dir_on_path() {
  local path
  if path="$(command -v "$1")"; then dirname "$path"; fi
}

# The first .NET whose SDK resolves global.json (dotnet itself applies the pin and its rollForward rule): PATH first,
# then the default folders of Microsoft's installers (the install script's ~/.dotnet, the macOS package's
# /usr/local/share/dotnet, the Linux packages' /usr/share/dotnet and /usr/lib/dotnet).
find_dotnet() {
  local dir
  DOTNET_DIR=""
  for dir in "$(dir_on_path dotnet)" "$HOME/.dotnet" "$SYSTEM_ROOT/usr/local/share/dotnet" \
      "$SYSTEM_ROOT/usr/share/dotnet" "$SYSTEM_ROOT/usr/lib/dotnet"; do
    if [ -n "$dir" ] && [ -x "$dir/dotnet" ] && DOTNET_VERSION="$(cd "$REPO_ROOT" && "$dir/dotnet" --version 2> /dev/null)"; then
      DOTNET_DIR="$dir"
      return 0
    fi
  done
  return 1
}

# rustup on PATH, else in rustup's default folder.
find_rustup() {
  local dir
  CARGO_BIN=""
  for dir in "$(dir_on_path rustup)" "$CARGO_HOME_DIR/bin"; do
    if [ -n "$dir" ] && [ -x "$dir/rustup" ]; then CARGO_BIN="$dir"; return 0; fi
  done
  return 1
}

# The pinned Zig on PATH, else in devsetup's Zig folder.
find_zig() {
  local dir
  ZIG_DIR=""
  for dir in "$(dir_on_path zig)" "$ZIG_HOME/$(pin zig)"; do
    if [ -n "$dir" ] && [ -x "$dir/zig" ] && [ "$("$dir/zig" version 2> /dev/null)" = "$(pin zig)" ]; then
      ZIG_DIR="$dir"
      return 0
    fi
  done
  return 1
}

# What was found goes on PATH for this script's child processes (rustup's proxies, the build).
use_found_tools() {
  local dir
  for dir in "$ZIG_DIR" "$CARGO_BIN" "$DOTNET_DIR"; do
    case ":$PATH:" in
      *":$dir:"*) ;;
      *) if [ -n "$dir" ]; then PATH="$dir:$PATH"; fi ;;
    esac
  done
  export PATH
}

# On macOS /usr/bin/git and /usr/bin/python3 are stubs that ask for the Xcode Command Line Tools; they count only once
# those are installed.
have_command() {
  local path
  path="$(command -v "$1")" || return 1
  if [ "$OS" = osx ] && [ "$path" = "/usr/bin/$1" ] && ! xcode-select -p > /dev/null 2>&1; then return 1; fi
  DETAIL="$path"
}

# ---- The requirements ---------------------------------------------------------------------------------------------
# id|label|install group (or "admin")|the steps a gap blocks. The steps:
#   build   dotnet build
#   app     the real app: `eng/devsetup.sh run` (eng/build-install-layout.sh, then the loader and the host)
#   gui     the desktop on Linux (`eng/devsetup.sh run gui`)
#   rust    the Rust quality gate, eng/rust-checks.sh

requirements() {
  echo "dotnet|.NET SDK|dotnet|build app"
  echo "git|git|admin|build app"
  echo "python3|python3|admin|build app"
  echo "linker|C linker|admin|app rust"
  echo "rustup|rustup|rust|app rust"
  echo "rust|Rust (product)|rust|app rust"
  echo "rules|Rust (custom rules)|rust-checks|rust"
  echo "cargo-llvm-cov|cargo-llvm-cov|rust-checks|rust"
  echo "cargo-nextest|cargo-nextest|rust-checks|rust"
  echo "cargo-dylint|cargo-dylint|rust-checks|rust"
  echo "dylint-link|dylint-link|rust-checks|rust"
  if [ "$OS" = linux ]; then
    echo "zig|Zig|zig|app"
    echo "cargo-zigbuild|cargo-zigbuild|zig|app"
    echo "jq|jq|admin|app"
    echo "cef-libraries|CEF system libraries|admin|gui"
  fi
}

STEPS="build app rust"
if [ "$OS" = linux ]; then STEPS="build app gui rust"; fi
step_name() {
  case "$1" in
    build) echo "build (dotnet build)" ;;
    app) echo "real app (eng/devsetup.sh run: eng/build-install-layout.sh $RID, the loader, the host)" ;;
    gui) echo "desktop (eng/devsetup.sh run gui)" ;;
    rust) echo "Rust checks (eng/rust-checks.sh)" ;;
  esac
}

# check_<id>: 0 when the requirement is met. DETAIL says what was found, or why it does not count.
DETAIL=""

check_dotnet() {
  if find_dotnet; then DETAIL="$DOTNET_VERSION  $DOTNET_DIR"; return 0; fi
  DETAIL="no .NET SDK $DOTNET_PIN (global.json) on PATH or in its default folders"
  return 1
}
check_git() { have_command git || { DETAIL="not found"; return 1; }; }
check_python3() { have_command python3 || { DETAIL="not found"; return 1; }; }
check_linker() {
  if [ "$OS" = osx ]; then
    DETAIL="$(xcode-select -p 2> /dev/null)" || { DETAIL="no Xcode Command Line Tools"; return 1; }
  else
    have_command cc || { DETAIL="no cc"; return 1; }
  fi
}
check_jq() { have_command jq || { DETAIL="not found"; return 1; }; }

check_rustup() {
  if find_rustup; then
    DETAIL="$CARGO_BIN"
    if ! command -v rustup > /dev/null; then DETAIL="$DETAIL (not on your PATH; devsetup uses it directly)"; fi
    return 0
  fi
  DETAIL="not on PATH or in $CARGO_HOME_DIR/bin"
  return 1
}

# A pinned toolchain with every component and target its rust-toolchain.toml names.
check_toolchain() {
  local file="$1" channel missing="" item base installed toolchains
  channel="$(toml_value "$file" channel)"
  find_rustup || { DETAIL="needs rustup"; return 1; }
  # Read the whole list before matching: piped into grep -q, rustup can be cut off mid-write once grep has its match,
  # and under pipefail that broken pipe reads as "not installed".
  toolchains="$("$CARGO_BIN/rustup" toolchain list)"
  if ! grep -q "^$channel-" <<< "$toolchains"; then DETAIL="$channel not installed"; return 1; fi
  installed="$("$CARGO_BIN/rustup" component list --installed --toolchain "$channel")"
  while IFS= read -r item; do
    base="${item%-preview}"   # rustup lists llvm-tools-preview under its current name, llvm-tools
    grep -q "^$base\(-preview\)\{0,1\}-" <<< "$installed" || missing="$missing $item"
  done < <(toml_list "$file" components)
  installed="$("$CARGO_BIN/rustup" target list --installed --toolchain "$channel")"
  while IFS= read -r item; do
    grep -qx "$item" <<< "$installed" || missing="$missing $item"
  done < <(toml_list "$file" targets)
  if [ -n "$missing" ]; then DETAIL="$channel lacks:$missing"; return 1; fi
  DETAIL="$channel  ($(toml_list "$file" components | wc -l | tr -d ' ') components, $(toml_list "$file" targets | wc -l | tr -d ' ') targets)"
}
check_rust() { check_toolchain "$PRODUCT_TOOLCHAIN"; }
check_rules() { check_toolchain "$RULES_TOOLCHAIN"; }

# A cargo tool at its eng/dev-tools.json version, as eng/install-cargo-tool.sh records it (or cargo install, for one a
# developer built before).
check_cargo_tool() {
  local name="$1" want found
  want="$(pin "$name")"
  found="$(sed -n "s/^$name \([^ ]*\)$/\1/p" "$CARGO_HOME_DIR/.denice-cargo-tools" 2> /dev/null)"
  [ -n "$found" ] || found="$(sed -n "s/^\"$name \([^ ]*\) .*/\1/p" "$CARGO_HOME_DIR/.crates.toml" 2> /dev/null)"
  if [ "$found" = "$want" ] && [ -x "$CARGO_HOME_DIR/bin/$name" ]; then DETAIL="$want"; return 0; fi
  DETAIL="${found:-not installed}, pinned $want (eng/dev-tools.json)"
  return 1
}
check_cargo-llvm-cov() { check_cargo_tool cargo-llvm-cov; }
check_cargo-nextest() { check_cargo_tool cargo-nextest; }
check_cargo-dylint() { check_cargo_tool cargo-dylint; }
check_dylint-link() { check_cargo_tool dylint-link; }
check_cargo-zigbuild() { check_cargo_tool cargo-zigbuild; }

check_zig() {
  if find_zig; then DETAIL="$(pin zig)  $ZIG_DIR"; return 0; fi
  DETAIL="no Zig $(pin zig) (eng/dev-tools.json) on PATH or in $ZIG_HOME"
  return 1
}

# The packages eng/install-linux-cef-libraries.sh installs, its own list.
check_cef-libraries() {
  local package missing=""
  command -v dpkg-query > /dev/null || { DETAIL="cannot check without dpkg-query (the list is Ubuntu 24.04's)"; return 1; }
  while IFS= read -r package; do
    [ "$(dpkg-query -W -f='${db:Status-Status}' "$package" 2> /dev/null)" = installed ] || missing="$missing $package"
  done < <(bash "$REPO_ROOT/eng/install-linux-cef-libraries.sh" --list)
  if [ -n "$missing" ]; then DETAIL="missing:$missing"; return 1; fi
  DETAIL="all installed"
}

# The exact command for what devsetup does not install (it needs an administrator).
admin_command() {
  case "$OS:$1" in
    osx:*) echo "xcode-select --install" ;;
    linux:git) echo "sudo apt-get install git" ;;
    linux:python3) echo "sudo apt-get install python3" ;;
    linux:linker) echo "sudo apt-get install build-essential" ;;
    linux:jq) echo "sudo apt-get install jq" ;;
    linux:cef-libraries) echo "sudo bash eng/install-linux-cef-libraries.sh" ;;
  esac
}

# ---- Installing (no administrator rights, default places only) ----------------------------------------------------

# The installers are pinned in eng/dev-tools.json and come through eng/download-pinned.sh: our copy first, SHA-256 checked.
download_tool() { bash "$REPO_ROOT/eng/download-pinned.sh" --tool "$1" "$WORK/$1"; }

install_dotnet() {
  download_tool dotnet-install.sh
  bash "$WORK/dotnet-install.sh" --jsonfile "$REPO_ROOT/global.json"
}
install_rustup() {
  download_tool rustup-init.sh
  sh "$WORK/rustup-init.sh" -y --no-modify-path --default-toolchain none
}
install_toolchain() { find_rustup && ( cd "$(dirname "$1")" && "$CARGO_BIN/rustup" toolchain install ); }
install_rust() { install_toolchain "$PRODUCT_TOOLCHAIN"; }
install_rules() { install_toolchain "$RULES_TOOLCHAIN"; }
install_cargo_tool() { bash "$REPO_ROOT/eng/install-cargo-tool.sh" "$1" "$TRIPLE" "$CARGO_HOME_DIR"; }
install_cargo-llvm-cov() { install_cargo_tool cargo-llvm-cov; }
install_cargo-nextest() { install_cargo_tool cargo-nextest; }
install_cargo-dylint() { install_cargo_tool cargo-dylint; }
install_dylint-link() { install_cargo_tool dylint-link; }
install_cargo-zigbuild() { install_cargo_tool cargo-zigbuild; }
install_zig() {
  local version name
  version="$(pin zig)"
  name="zig-$ZIG_ARCH-linux-$version"
  bash "$REPO_ROOT/eng/download-pinned.sh" "$name.tar.xz" "$(pin "zig-$ZIG_ARCH-linux-sha256")" "$WORK/zig.tar.xz" \
    "https://ziglang.org/download/$version/$name.tar.xz"
  tar -xJf "$WORK/zig.tar.xz" -C "$WORK"
  mkdir -p "$ZIG_HOME"
  rm -rf "${ZIG_HOME:?}/$version"
  mv "$WORK/$name" "$ZIG_HOME/$version"
}

# ---- The report ---------------------------------------------------------------------------------------------------

# Checks every requirement whose group is in $1 ("all" for every one) and prints one line each; for "all", also which
# steps are ready. Sets GAPS (the number missing) and BLOCKED (the steps a gap blocks).
GAPS=0
BLOCKED=""
report() {
  local groups="$1" id label group steps status admin="" step
  GAPS=0
  BLOCKED=""
  echo "Denice devsetup: $(uname -s) $(uname -r), $(uname -m) ($RID)"
  echo
  while IFS='|' read -r id label group steps; do
    case " $groups " in *" all "* | *" $group "*) ;; *) continue ;; esac
    if "check_$id"; then
      status=ok
    else
      GAPS=$((GAPS + 1))
      BLOCKED="$BLOCKED $steps"
      status=MISSING
      if [ "$group" = admin ]; then
        status="MISSING (admin)"
        admin="$admin$(admin_command "$id")"$'\n'
      fi
    fi
    printf '  %-22s %-16s %s\n' "$label" "$status" "$DETAIL"
    if [ "$status" != ok ]; then printf '  %-22s %-16s blocks: %s\n' "" "" "$steps"; fi
    use_found_tools
  done < <(requirements)
  [ "$groups" = all ] || return 0
  echo
  for step in $STEPS; do
    case " $BLOCKED " in
      *" $step "*) echo "Blocked: $(step_name "$step")" ;;
      *) echo "Ready:   $(step_name "$step")" ;;
    esac
  done
  if [ "$OS" = linux ]; then
    echo "  (The Linux real app also builds its media libraries with eng/build-linux-media.sh, which checks its own"
    echo "   prerequisites; on hosts newer than glibc 2.27 that is Docker.)"
  fi
  if [ -n "$admin" ]; then
    echo
    echo "These need an administrator; devsetup does not install them. Run:"
    sort -u <<< "$admin" | sed '/^$/d; s/^/  /'
  fi
}

# In GitHub Actions the tools found go on PATH for the job's later steps too.
publish_path_to_github() {
  local dir
  [ -n "${GITHUB_PATH:-}" ] || return 0
  for dir in "$DOTNET_DIR" "$CARGO_BIN" "$ZIG_DIR"; do
    if [ -n "$dir" ]; then echo "$dir" >> "$GITHUB_PATH"; fi
  done
}

# ---- Build slots --------------------------------------------------------------------------------------------------

BUILD_SLOTS_DIR="${XDG_STATE_HOME:-$HOME/.local/state}/denice/build-slots"

physical_cores() {
  case "$OS" in
    osx) sysctl -n hw.physicalcpu ;;
    linux) lscpu -p=Core,Socket | grep -v '^#' | sort -u | wc -l | tr -d ' ' ;;
  esac
}

# The machine's number of build slots, max(1, physical cores / 4). Not in GitHub Actions: CI builds have no limit.
write_build_slots() {
  local cores slots
  if [ "${GITHUB_ACTIONS:-}" = true ]; then return 0; fi
  cores="$(physical_cores)"
  case "$cores" in '' | *[!0-9]*) die "could not count this machine's physical cores (got '$cores')" ;; esac
  slots=$((cores / 4))
  if [ "$slots" -lt 1 ]; then slots=1; fi
  mkdir -p "$BUILD_SLOTS_DIR"
  echo "$slots" > "$BUILD_SLOTS_DIR/count"
  echo
  echo "Build slots: at most $slots .NET build(s) at once on this machine ($cores physical cores / 4, at least 1),"
  echo "  in $BUILD_SLOTS_DIR/count. A build that finds every slot in use waits and says"
  echo "  'Waiting for a build slot ($slots in use)'; a slot frees when its build process exits, even a killed one."
  echo "  An IDE that keeps its build process alive (Visual Studio, Rider, VS Code's C# Dev Kit) holds a slot for as long"
  echo "  as that process lives: close the IDE (or its build server) when command-line builds wait on it."
}

# ---- Modes --------------------------------------------------------------------------------------------------------

USAGE="usage: eng/devsetup.sh [check | install [dotnet|rust|rust-checks|zig ...] | install probe | run [args ...]]"
mode="${1:-check}"
if [ $# -gt 0 ]; then shift; fi
case "$mode" in
  check)
    [ $# -eq 0 ] || die "$USAGE"
    report all
    if [ "$GAPS" -gt 0 ]; then
      echo
      echo "Not ready. eng/devsetup.sh install adds what it can, into your home folder (no administrator rights, no PATH"
      echo "or profile changes)."
      exit 1
    fi
    ;;
  install)
    if [ "${1:-}" = probe ] && [ "$#" -eq 1 ]; then
      exec python3 -IB "$REPO_ROOT/.github/actions/ci-proof-plan/yaml_tool.py"
    fi
    groups="${*:-all}"
    for group in $groups; do
      case "$OS:$group" in
        osx:zig) die "Zig is needed only for Linux builds" ;;
        *:all | *:dotnet | *:rust | *:rust-checks | *:zig) ;;
        *) die "$USAGE" ;;
      esac
    done
    WORK="$(mktemp -d)"
    trap 'rm -rf "$WORK"' EXIT
    while IFS='|' read -r id label group steps; do
      case " $groups " in *" all "* | *" $group "*) ;; *) continue ;; esac
      if [ "$group" = admin ]; then continue; fi
      if "check_$id"; then
        echo "devsetup: $label already installed, skipped"
      else
        echo "devsetup: installing $label"
        "install_$id"
      fi
      use_found_tools
    done < <(requirements)
    echo
    report "$groups"
    publish_path_to_github
    write_build_slots
    [ "$GAPS" -eq 0 ] || exit 1
    ;;
  run)
    WORK="$(mktemp -d)"
    trap 'rm -rf "$WORK"' EXIT
    needed=" app "
    if [ "${1:-}" = gui ]; then needed=" app gui "; fi
    report all > "$WORK/report"
    for step in $BLOCKED; do
      case "$needed" in
        *" $step "*)
          cat "$WORK/report"
          echo
          echo "Not ready to run. eng/devsetup.sh install adds what it can." >&2
          exit 1
          ;;
      esac
    done
    # The real app, unsigned: both halves with one version stamp (channel local), versions beside the app.
    out="$REPO_ROOT/.private/local/$RID"
    "$REPO_ROOT/eng/build-install-layout.sh" "$RID" "$out" local
    # The loader starts the newest version's host, which loads Denice Runtime into its own address space.
    case "$OS" in
      osx) loader="$out/Denice.app/Contents/MacOS/denice" ;;
      *) loader="$out/denice" ;;
    esac
    exec "$loader" "$@"
    ;;
  *) die "$USAGE" ;;
esac

