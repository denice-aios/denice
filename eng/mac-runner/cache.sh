#!/bin/bash
# The development-Mac runner's persistent, verified tool cache (Tim approved 2026-11-29:
# handoff/intel-mac-gpu/CACHE-AMENDMENT.md). Only tool payloads persist between jobs, inside the runner's own folder;
# checkout, build outputs and per-job homes stay in _work and are deleted after every job. remove.sh deletes the cache
# with the folder. Nothing here reads or changes the Mac user's own .NET, Rust or NuGet installations.
#
#   cache.sh root RUNNER_TEMP   print the cache folder: <runner folder>/cache, only if the runner's ownership marker is there
#   cache.sh dotnet CACHE       verify (or refill) the pinned .NET SDK; print its folder
#   cache.sh rust CACHE         verify (or refill) the pinned Rust toolchain; print the folder holding rustup and its proxies
#   cache.sh nuget CACHE        verify the NuGet packages folder (removing any package that fails); print it
#
# Integrity, what is actually checked:
#   SDK   the tarball's SHA-512 against Microsoft's release metadata before extraction; on every use, every installed
#         file against the SHA-256 manifest written at extraction, and `dotnet --version` against global.json.
#   Rust  rustup checks each component's SHA-256 from the dist manifest when installing; on every use, every file of
#         the pinned toolchain against the SHA-256 manifest written after installation, `rustc --version` against
#         rust/rust-toolchain.toml, and every target the toml names.
#   NuGet each cached package's .nupkg against its recorded SHA-512 (.nupkg.sha512) and the presence of NuGet's
#         completion marker (.nupkg.metadata). Extracted files are not re-hashed; a package whose archive fails, or
#         whose extraction is incomplete, is deleted and restored again.
# A failed SDK or Rust check deletes that part of the cache and refills it from the verified source.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd -P); repo=$(cd "$here/../.." && pwd -P)
MARKER_TEXT="denice self-hosted osx-x64 runner (eng/mac-runner/start.sh)"
METADATA_URL="${DENICE_CACHE_SDK_METADATA_URL:-https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json}"
RUSTUP_INIT_URL="${DENICE_CACHE_RUSTUP_INIT_URL:-https://sh.rustup.rs}"
TOML_DIR="${DENICE_CACHE_RUST_TOML_DIR:-$repo/rust}"
SDK_RID="${DENICE_CACHE_SDK_RID:-osx-x64}"
log() { echo "cache.sh: $*" >&2; }
die() { log "$*"; exit 1; }
py() { "$(command -v python3 || command -v python)" "$@"; }

# Every regular file under $1 (relative path), hashed; written to and checked against $1/../<name>.manifest.
write_manifest() { ( cd "$1" && find . -type f -print0 | LC_ALL=C sort -z | xargs -0 shasum -a 256 ) > "$2"; }
check_manifest() { [[ -f "$2" ]] && ( cd "$1" && shasum -a 256 -c --quiet "$2" > /dev/null 2>&1 ) \
  && [[ "$(cd "$1" && find . -type f | wc -l | tr -d ' ')" == "$(wc -l < "$2" | tr -d ' ')" ]]; }

cmd_root() {
  local root
  root=$(cd "$1/../.." && pwd -P)
  [[ -f "$root/.denice-runner-owned" && ! -L "$root/.denice-runner-owned" && "$(sed -n 1p "$root/.denice-runner-owned")" == "$MARKER_TEXT" ]] \
    || die "$root is not the development-Mac runner's owned folder (no marker); no cache"
  echo "$root/cache"
}

cmd_dotnet() {
  local cache="$1" version dir
  version=$(py -c 'import json,sys; print(json.load(open(sys.argv[1]))["sdk"]["version"])' "$repo/global.json")
  dir="$cache/dotnet/$version"
  if [[ -f "$dir.verified" ]] && [[ "$(sed -n 1p "$dir.verified")" == "$version" ]] && check_manifest "$dir" "$dir.manifest" \
     && [[ "$("$dir/dotnet" --version 2> /dev/null)" == "$version" ]]; then
    log "SDK $version: verified, reused"; echo "$dir"; return
  fi
  log "SDK $version: missing or failed verification; refilling"
  rm -rf -- "$dir" "$dir.verified" "$dir.manifest" "$dir.partial"
  mkdir -p "$cache/dotnet"
  local meta url sha tgz
  meta=$(mktemp); tgz=$(mktemp)
  curl -fsSL --retry 3 "$METADATA_URL" -o "$meta"
  read -r url sha < <(py -c '
import json,sys
d=json.load(open(sys.argv[1]))
for r in d["releases"]:
    s=r.get("sdk",{})
    if s.get("version")==sys.argv[2]:
        for f in s["files"]:
            if f["rid"]==sys.argv[3] and f["name"].endswith(".tar.gz"):
                print(f["url"], f["hash"]); sys.exit(0)
sys.exit(1)' "$meta" "$version" "$SDK_RID") || die "no $SDK_RID tarball for SDK $version in $METADATA_URL"
  curl -fsSL --retry 3 "$url" -o "$tgz"
  [[ "$(shasum -a 512 "$tgz" | cut -d' ' -f1)" == "$sha" ]] || { rm -f "$tgz" "$meta"; die "SDK tarball SHA-512 differs from the release metadata ($url)"; }
  mkdir -p "$dir.partial" && tar -xzf "$tgz" -C "$dir.partial"
  rm -f "$tgz" "$meta"
  [[ "$("$dir.partial/dotnet" --version 2> /dev/null)" == "$version" ]] || { rm -rf -- "$dir.partial"; die "the extracted SDK is not $version"; }
  write_manifest "$dir.partial" "$dir.manifest"
  mv "$dir.partial" "$dir"
  printf '%s\n%s\n%s\n' "$version" "$url" "$sha" > "$dir.verified"
  log "SDK $version: filled and verified (SHA-512 ${sha:0:16}...)"
  echo "$dir"
}

# The pinned channel and targets from rust/rust-toolchain.toml.
toml_field() { py -c '
import re,sys
t=open(sys.argv[1]).read()
if sys.argv[2]=="channel":
    print(re.search(r"^channel\s*=\s*\"([^\"]+)\"",t,re.M).group(1))
else:
    m=re.search(r"^targets\s*=\s*\[([^\]]*)\]",t,re.M|re.S)
    print(" ".join(re.findall(r"\"([^\"]+)\"",m.group(1))) if m else "")' "$TOML_DIR/rust-toolchain.toml" "$1"; }

cmd_rust() {
  local cache="$1" channel targets host tc bin
  channel=$(toml_field channel); targets=$(toml_field targets)
  export RUSTUP_HOME="$cache/rustup" CARGO_HOME="$cache/rustup-bin"
  bin="$CARGO_HOME/bin"
  rust_valid() {
    [[ -x "$bin/rustup" && -f "$cache/rust.verified" ]] || return 1
    [[ "$(sed -n 1p "$cache/rust.verified")" == "$channel" && "$(sed -n 2p "$cache/rust.verified")" == "$targets" ]] || return 1
    host=$(cd "$TOML_DIR" && "$bin/rustc" -vV 2> /dev/null | sed -n 's/^host: //p'); [[ -n "$host" ]] || return 1
    tc="$RUSTUP_HOME/toolchains/$channel-$host"
    [[ -d "$tc" ]] && check_manifest "$tc" "$cache/rust.manifest" || return 1
    ( cd "$TOML_DIR" && "$bin/rustc" --version ) | grep -q "^rustc $channel " || return 1
    local installed t
    installed=$(cd "$TOML_DIR" && "$bin/rustup" target list --installed)
    for t in $targets; do grep -qx "$t" <<< "$installed" || return 1; done
  }
  if rust_valid; then log "Rust $channel: verified, reused"; echo "$bin"; return; fi
  log "Rust $channel: missing or failed verification; refilling"
  rm -rf -- "$RUSTUP_HOME" "$CARGO_HOME" "$cache/rust.verified" "$cache/rust.manifest"
  mkdir -p "$cache"
  local init; init=$(mktemp)
  local proto=(--proto '=https' --tlsv1.2)
  [[ "$RUSTUP_INIT_URL" == https://* ]] || proto=()   # only test-cache.sh's file:// stand-in
  curl ${proto[@]+"${proto[@]}"} -sSf --retry 3 "$RUSTUP_INIT_URL" -o "$init"
  sh "$init" -y --no-modify-path --profile minimal --default-toolchain none > /dev/null
  rm -f "$init"
  ( cd "$TOML_DIR" && "$bin/rustup" toolchain install ) > /dev/null   # rustup verifies every component's SHA-256
  host=$(cd "$TOML_DIR" && "$bin/rustc" -vV | sed -n 's/^host: //p')
  tc="$RUSTUP_HOME/toolchains/$channel-$host"
  [[ -d "$tc" ]] || die "rustup did not install $channel-$host"
  write_manifest "$tc" "$cache/rust.manifest"
  printf '%s\n%s\n' "$channel" "$targets" > "$cache/rust.verified"
  rust_valid || die "the freshly installed Rust $channel does not verify"
  log "Rust $channel: filled and verified"
  echo "$bin"
}

cmd_nuget() {
  local dir="$1/nuget" removed=0 kept=0 pkg version sha
  mkdir -p "$dir"
  for version in "$dir"/*/*/; do
    [[ -d "$version" ]] || continue
    version=${version%/}
    pkg=$(ls "$version"/*.nupkg 2> /dev/null | head -1)
    sha=$(ls "$version"/*.nupkg.sha512 2> /dev/null | head -1)
    if [[ -n "$pkg" && -n "$sha" && -f "$version/.nupkg.metadata" ]] \
       && [[ "$(py -c 'import base64,hashlib,sys; print(base64.b64encode(hashlib.sha512(open(sys.argv[1],"rb").read()).digest()).decode())' "$pkg")" == "$(tr -d '\r\n' < "$sha")" ]]; then
      kept=$((kept + 1))
    else
      rm -rf -- "$version"; removed=$((removed + 1))
    fi
  done
  log "NuGet: $kept packages verified, $removed removed for a failed or incomplete archive"
  echo "$dir/"
}

case "${1:-}" in
  root) cmd_root "${2:?RUNNER_TEMP}";;
  dotnet) cmd_dotnet "${2:?CACHE}";;
  rust) cmd_rust "${2:?CACHE}";;
  nuget) cmd_nuget "${2:?CACHE}";;
  *) echo "usage: cache.sh root RUNNER_TEMP | dotnet CACHE | rust CACHE | nuget CACHE" >&2; exit 2;;
esac
