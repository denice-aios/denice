#!/bin/bash
# Checks eng/mac-runner/cache.sh's verify-or-refill behaviour with local stand-ins (file:// sources, a fake SDK
# tarball, a fake rustup), in temporary folders only: valid reuse without fetching, stale or tampered entries refilled,
# a tarball with the wrong SHA-512 refused, missing targets refilled, failed NuGet archives removed, and the cache
# root refused outside the runner's marked folder. Nothing touches the real runner folder or the network.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd -P); repo=$(cd "$here/../.." && pwd -P)
T=$(mktemp -d "${TMPDIR:-/tmp}/denice-cache-test.XXXXXX")
failures=0
ok() { echo "ok   $1"; }
bad() { echo "FAIL $1"; sed 's/^/     /' "$T/log" 2> /dev/null | tail -5; failures=$((failures + 1)); }
cache() { bash "$here/cache.sh" "$@" 2> "$T/log" | tail -1; }   # the last line: a login shell may print first
version=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["sdk"]["version"])' "$repo/global.json")

# --- SDK stand-in: a tarball whose dotnet prints the pinned version, and release metadata naming its SHA-512.
mkdir -p "$T/sdk-src/sdk" && printf '#!/bin/sh\n[ "$1" = --version ] && echo %s\n' "$version" > "$T/sdk-src/dotnet" && chmod +x "$T/sdk-src/dotnet"
echo payload > "$T/sdk-src/sdk/file.dll"
tar -czf "$T/sdk.tar.gz" -C "$T/sdk-src" .
meta() { python3 - "$T/meta.json" "$version" "file://$T/sdk.tar.gz" "$1" <<'EOF'
import json,sys
json.dump({"releases":[{"sdk":{"version":sys.argv[2],"files":[{"rid":"osx-x64","name":"dotnet-sdk-osx-x64.tar.gz","url":sys.argv[3],"hash":sys.argv[4]}]}}]},open(sys.argv[1],"w"))
EOF
}
meta "$(shasum -a 512 "$T/sdk.tar.gz" | cut -d' ' -f1)"
export DENICE_CACHE_SDK_METADATA_URL="file://$T/meta.json"
C="$T/cache"
d=$(cache dotnet "$C") && [[ -x "$d/dotnet" ]] && grep -q 'filled and verified' "$T/log" && ok "SDK: filled from a tarball matching the release SHA-512" || bad "SDK fill"
DENICE_CACHE_SDK_METADATA_URL="file://$T/missing.json" cache dotnet "$C" > /dev/null && grep -q 'verified, reused' "$T/log" && ok "SDK: a valid cache is reused without fetching" || bad "SDK reuse"
echo tampered >> "$C/dotnet/$version/sdk/file.dll"
cache dotnet "$C" > /dev/null && grep -q 'refilling' "$T/log" && [[ "$(cat "$C/dotnet/$version/sdk/file.dll")" == payload ]] && ok "SDK: a tampered file is detected and refilled" || bad "SDK tamper"
echo extra > "$C/dotnet/$version/sdk/extra.dll"
cache dotnet "$C" > /dev/null && grep -q 'refilling' "$T/log" && [[ ! -e "$C/dotnet/$version/sdk/extra.dll" ]] && ok "SDK: an added file is detected and refilled" || bad "SDK added file"
sed -i.bak 1s/.*/9.9.9/ "$C/dotnet/$version.verified"
cache dotnet "$C" > /dev/null && grep -q 'refilling' "$T/log" && ok "SDK: a stale version record is refilled" || bad "SDK stale"
meta "$(printf '0%.0s' $(seq 128))"; rm -rf "$C/dotnet"
cache dotnet "$C" > /dev/null; rc=$?
[[ $rc -ne 0 && ! -e "$C/dotnet/$version" ]] && grep -q 'SHA-512 differs' "$T/log" && ok "SDK: a tarball with the wrong SHA-512 is refused, nothing cached" || bad "SDK wrong hash"

# --- Rust stand-in: an init script that installs fake rustup/rustc proxies; rustup records its installed targets.
cat > "$T/rustup-init.sh" <<'EOF'
mkdir -p "$CARGO_HOME/bin"
cat > "$CARGO_HOME/bin/rustup" <<'R'
#!/bin/bash
tc="$RUSTUP_HOME/toolchains/1.100.0-x86_64-apple-darwin"
case "$1 $2" in
  "toolchain install") mkdir -p "$tc/lib"; echo std > "$tc/lib/libstd.rlib"
    sed -n '/^targets/,/]/p' rust-toolchain.toml | grep -o '"[^"]*"' | tr -d '"' > "$RUSTUP_HOME/installed-targets";;
  "target list") cat "$RUSTUP_HOME/installed-targets";;
  "show home") echo "$RUSTUP_HOME";;
esac
R
printf '#!/bin/bash\n[ "$1" = -vV ] && { echo "rustc 1.100.0 (fake)"; echo "host: x86_64-apple-darwin"; exit; }\necho "rustc 1.100.0 (fake)"\n' > "$CARGO_HOME/bin/rustc"
chmod +x "$CARGO_HOME/bin/rustup" "$CARGO_HOME/bin/rustc"
EOF
# It is "our copy" of the pinned installer (eng/download-pinned.sh), pinned in a stand-in eng/dev-tools.json.
mkdir -p "$T/mirror"
printf '{\n  "rustup": "0.0.1",\n  "rustup-init.sh-sha256": "%s"\n}\n' "$(shasum -a 256 "$T/rustup-init.sh" | cut -d' ' -f1)" > "$T/dev-tools.json"
export DENICE_DEV_TOOLS="$T/dev-tools.json" DENICE_DOWNLOAD_MIRROR="file://$T/mirror" DENICE_DOWNLOAD_PAUSE=0
cp "$T/rustup-init.sh" "$T/mirror/$(bash "$repo/eng/download-pinned.sh" --tool-plan | tail -1 | cut -d' ' -f1)"
b=$(cache rust "$C") && [[ -x "$b/rustc" ]] && grep -q 'filled and verified' "$T/log" && ok "Rust: filled from the pinned installer, toolchain manifest and targets recorded" || bad "Rust fill"
DENICE_DOWNLOAD_MIRROR="file://$T/missing" cache rust "$C" > /dev/null && grep -q 'verified, reused' "$T/log" && ok "Rust: a valid cache is reused without fetching" || bad "Rust reuse"
echo tampered >> "$C/rustup/toolchains/1.100.0-x86_64-apple-darwin/lib/libstd.rlib"
cache rust "$C" > /dev/null && grep -q 'refilling' "$T/log" && ok "Rust: a tampered toolchain file is detected and refilled" || bad "Rust tamper"
sed -i.bak '/aarch64-unknown-linux-gnu/d' "$C/rustup/installed-targets"
cache rust "$C" > /dev/null && grep -q 'refilling' "$T/log" && ok "Rust: a missing pinned target is detected and refilled" || bad "Rust target"

# --- NuGet: a valid package kept, a tampered archive and an incomplete extraction removed.
pkg() { mkdir -p "$C/nuget/$1/1.0.0"; echo "$1" > "$C/nuget/$1/1.0.0/$1.1.0.0.nupkg"
  python3 -c 'import base64,hashlib,sys; print(base64.b64encode(hashlib.sha512(open(sys.argv[1],"rb").read()).digest()).decode())' "$C/nuget/$1/1.0.0/$1.1.0.0.nupkg" > "$C/nuget/$1/1.0.0/$1.1.0.0.nupkg.sha512"
  echo '{}' > "$C/nuget/$1/1.0.0/.nupkg.metadata"; }
pkg good; pkg tampered; pkg incomplete
echo x >> "$C/nuget/tampered/1.0.0/tampered.1.0.0.nupkg"; rm "$C/nuget/incomplete/1.0.0/.nupkg.metadata"
cache nuget "$C" > /dev/null && [[ -d "$C/nuget/good/1.0.0" && ! -e "$C/nuget/tampered/1.0.0" && ! -e "$C/nuget/incomplete/1.0.0" ]] \
  && ok "NuGet: valid package kept; failed archive and incomplete extraction removed" || bad "NuGet"

# --- The cache root exists only inside the runner's marked folder.
mkdir -p "$T/runner/_work/_temp"
cache root "$T/runner/_work/_temp" > /dev/null; [[ $? -ne 0 ]] && ok "root: refused without the runner's ownership marker" || bad "root unmarked"
printf '%s\n%s\n' "denice self-hosted osx-x64 runner (eng/mac-runner/start.sh)" "$(cd "$T/runner" && pwd -P)" > "$T/runner/.denice-runner-owned"
[[ "$(cache root "$T/runner/_work/_temp")" == "$(cd "$T/runner" && pwd -P)/cache" ]] && ok "root: <runner folder>/cache inside the marked folder" || bad "root marked"

# --- Shell startup noise (run 46280373774 job 141400990740): a BASH_ENV that prints must not reach any captured path.
printf 'echo "Now using node v22.16.0 (npm v10.9.2)"\n' > "$T/noisy-bash-env"
meta "$(shasum -a 512 "$T/sdk.tar.gz" | cut -d' ' -f1)"
[[ "$(BASH_ENV="$T/noisy-bash-env" bash "$here/cache.sh" root "$T/runner/_work/_temp" 2> /dev/null | head -1)" == "Now using node"* ]] \
  && ok "noise: a noisy BASH_ENV does pollute a plain captured cache.sh call (the hazard is real)" || bad "noise hazard"
: > "$T/path"; : > "$T/env"
BASH_ENV="$T/noisy-bash-env" bash "$here/use-cache.sh" "$T/runner/_work/_temp" "$T/path" "$T/env" > "$T/log" 2>&1
clean=yes
while IFS= read -r line; do [[ "$line" == /* ]] || clean=no; done < "$T/path"
while IFS= read -r line; do [[ "$line" =~ ^[A-Z_]+=/ ]] || clean=no; done < "$T/env"
[[ $clean == yes && $(wc -l < "$T/path") -eq 2 && $(wc -l < "$T/env") -eq 4 ]] && ! grep -q 'Now using' "$T/path" "$T/env" \
  && ok "noise: use-cache.sh hands the job only clean absolute paths under a noisy BASH_ENV" || { cat "$T/path" "$T/env" > "$T/log"; bad "noise: use-cache.sh"; }

echo "test-cache.sh: $failures failure(s); temporary folders left in $T"
[[ $failures -eq 0 ]]
