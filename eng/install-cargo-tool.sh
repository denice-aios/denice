#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Installs one cargo tool at its eng/dev-tools.json version as a prebuilt program, instead of compiling it with
# `cargo install` (Tim, Dec 17: "Cargo tools ... installed as pinned prebuilt programs, hash-checked, mirrored in
# ci-mirror"). eng/devsetup.sh and eng/devsetup.ps1 (under Git Bash) install through this, so CI and developers get the
# same programs.
#
#   eng/install-cargo-tool.sh <tool> <triple> <cargo-home>   installs <cargo-home>/bin/<tool>[.exe] and records
#                                                            "<tool> <version>" in <cargo-home>/.denice-cargo-tools
#   eng/install-cargo-tool.sh --plan                         one line per tool and triple: <tool> <triple> <version>
#                                                            <name of our copy> <sha256 or "ours"> <original url or "">
#
# Each archive comes through eng/download-pinned.sh: our copy in the ci-mirror release first, then the project's own
# release, kept only when its SHA-256 is the eng/dev-tools.json pin "<tool>-<triple>-sha256". A triple with no such pin
# has no build published by the project at that version (cargo-dylint and dylint-link publish none for
# x86_64-apple-darwin or aarch64-pc-windows-msvc): .github/workflows/ci-mirror-tools.yml builds it once at the pinned
# version and stores our copy, with its SHA-256 beside it, and this installs that copy, checked against that SHA-256.
# cargo-nextest publishes one universal macOS archive for both Mac processors: each Mac triple's pin is that archive's
# SHA-256, and our copy of it is stored once per triple, under that triple's name, as every other tool's is.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEV_TOOLS="$REPO_ROOT/eng/dev-tools.json"
TOOLS=(cargo-llvm-cov cargo-nextest cargo-dylint dylint-link cargo-zigbuild)
DESKTOP_TRIPLES=(aarch64-apple-darwin x86_64-apple-darwin x86_64-pc-windows-msvc aarch64-pc-windows-msvc
  x86_64-unknown-linux-gnu aarch64-unknown-linux-gnu)
LINUX_TRIPLES=(x86_64-unknown-linux-gnu aarch64-unknown-linux-gnu)

# The revision of our own build's recipe (.github/workflows/ci-mirror-tools.yml), in each copy's name: a stored copy is
# never replaced, so a changed recipe stores under a new name. Revision 1 (Dec 17) linked the Intel Mac runner's Homebrew
# libgit2 and ran on no other Mac; revision 2 builds libgit2 into the program.
OUR_BUILD=2
die() { echo "install-cargo-tool.sh: $*" >&2; exit 2; }
pin() { sed -n "s/^[[:space:]]*\"$1\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$DEV_TOOLS"; }

# The triples a tool is installed on: cargo-zigbuild only links the Linux programs (devsetup's zig group, Linux only).
triples() { if [[ $1 == cargo-zigbuild ]]; then echo "${LINUX_TRIPLES[@]}"; else echo "${DESKTOP_TRIPLES[@]}"; fi; }

# <tool> <triple>: sets VERSION, SHA256 (empty for our own build), COPY (the name of our copy), ORIGINAL (the project's
# address, empty for our own build) and EXT.
describe() {
  local tool=$1 triple=$2
  VERSION=$(pin "$tool")
  [[ -n $VERSION ]] || die "eng/dev-tools.json has no \"$tool\""
  SHA256=$(pin "$tool-$triple-sha256")
  EXT=tar.gz
  if [[ -z $SHA256 ]]; then
    COPY="$tool-$VERSION-$triple-denice-build$OUR_BUILD.tar.gz"
    ORIGINAL=
    return
  fi
  case "$tool" in
    cargo-llvm-cov) ORIGINAL="https://github.com/taiki-e/cargo-llvm-cov/releases/download/v$VERSION/cargo-llvm-cov-$triple.tar.gz" ;;
    cargo-nextest)
      local published=$triple
      case "$triple" in *-apple-darwin) published=universal-apple-darwin ;; esac
      ORIGINAL="https://github.com/nextest-rs/nextest/releases/download/cargo-nextest-$VERSION/cargo-nextest-$VERSION-$published.tar.gz" ;;
    cargo-dylint | dylint-link) ORIGINAL="https://github.com/trailofbits/dylint/releases/download/v$VERSION/$tool-$triple-v$VERSION.tar.gz" ;;
    cargo-zigbuild)
      EXT=tar.xz
      ORIGINAL="https://github.com/rust-cross/cargo-zigbuild/releases/download/v$VERSION/cargo-zigbuild-$triple.tar.xz" ;;
    *) die "unknown tool $tool" ;;
  esac
  # The project's file names do not all carry the version; ours do, so two versions never share a name.
  COPY="$tool-$VERSION-$triple.$EXT"
}

if [[ $# -eq 1 && $1 == --plan ]]; then
  for tool in "${TOOLS[@]}"; do
    for triple in $(triples "$tool"); do
      describe "$tool" "$triple"
      echo "$tool $triple $VERSION $COPY ${SHA256:-ours} $ORIGINAL"
    done
  done
  exit 0
fi
[[ $# -eq 3 ]] || die 'usage: install-cargo-tool.sh <tool> <triple> <cargo-home> | --plan'
tool=$1 triple=$2 cargo_home=$3
case " ${TOOLS[*]} " in *" $tool "*) ;; *) die "unknown tool $tool (the tools: ${TOOLS[*]})" ;; esac
case " $(triples "$tool") " in *" $triple "*) ;; *) die "$tool is not installed on $triple" ;; esac
describe "$tool" "$triple"
download=(bash "$REPO_ROOT/eng/download-pinned.sh")
if [[ -z $SHA256 ]]; then
  status=0
  SHA256=$("${download[@]}" --stored-sha256 "$COPY") || status=$?
  if ((status == 3)); then
    die "no build of $tool $VERSION is published for $triple, and ours is not stored yet ($COPY; .github/workflows/ci-mirror-tools.yml stores it after the pin reaches working)"
  fi
  ((status == 0)) || exit "$status"
  # The last line only: a shell startup file (BASH_ENV) may print before the script does.
  SHA256=$(tail -n 1 <<< "$SHA256")
  [[ $SHA256 =~ ^[[:xdigit:]]{64}$ ]] || die "the SHA-256 stored for $COPY is not one: $SHA256"
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
"${download[@]}" "$COPY" "$SHA256" "$work/archive.$EXT" "$ORIGINAL"
mkdir "$work/unpacked"
# Relative paths only: Git Bash's tar reads "C:/..." as a remote host.
( cd "$work" && if [[ $EXT == tar.xz ]]; then tar -xJf "archive.$EXT" -C unpacked; else tar -xzf "archive.$EXT" -C unpacked; fi )
exe=
case "$triple" in *-windows-*) exe=.exe ;; esac
program=$(find "$work/unpacked" -type f -name "$tool$exe" | head -n 2)
[[ -n $program && $(wc -l <<< "$program") -eq 1 ]] || die "$COPY does not hold exactly one $tool$exe"
mkdir -p "$cargo_home/bin"
cp "$program" "$cargo_home/bin/$tool$exe.new"
chmod 0755 "$cargo_home/bin/$tool$exe.new"
mv -f "$cargo_home/bin/$tool$exe.new" "$cargo_home/bin/$tool$exe"
# The record devsetup checks (cargo install's own .crates.toml lists only what cargo install built).
record="$cargo_home/.denice-cargo-tools"
{ if [[ -f $record ]]; then grep -v "^$tool " "$record" || true; fi; echo "$tool $VERSION"; } > "$record.new"
mv -f "$record.new" "$record"
echo "install-cargo-tool: $tool $VERSION ($triple) into $cargo_home/bin from $COPY (SHA-256 $SHA256)" >&2
