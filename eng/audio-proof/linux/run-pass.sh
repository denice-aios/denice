#!/bin/bash
# Host side of stages L1/L2: copies the checkout (no bin/obj/.git), computes the version, and runs one pass in the
# test-only container.
# Usage (from the repository root): bash eng/audio-proof/linux/run-pass.sh <pipewire|pulseaudio|alsa> <out-dir> [baseline 0|1] [media reference .f32]
# The optional media reference is an unredirected baseline sink capture; the media-element row is judged against its fade.
# DENICE_AUDIO_PROOF_CATEGORY selects the test category (default AudioRedirectionProof); AudioRedirectionTtsExtension runs
# the Linux page speech proof instead (the production speech bridge with the test-only stub engine), whose verdicts are in
# <out-dir>/run/evidence/tts-extension.json.
set -u
PASS=$1 OUT=$2 BASELINE=${3:-0} REFERENCE=${4:-}
CATEGORY=${DENICE_AUDIO_PROOF_CATEGORY:-AudioRedirectionProof}
SERVER=$PASS; [ "$PASS" = alsa ] && SERVER=none
ROOT=$(pwd)
SRC=$OUT/src
rm -rf "$OUT" && mkdir -p "$SRC" "$OUT/run"
rsync -a --exclude bin --exclude obj --exclude .git --exclude TestResults --exclude handoff "$ROOT/" "$SRC/"
# The patched CefGlue package (eng/cefglue/build.sh) is the only source nuget.config maps CefGlue.Next.Core to.
mkdir -p "$SRC/eng/obj" && cp -R "$ROOT/eng/obj/cefglue" "$SRC/eng/obj/cefglue"
chmod 777 "$OUT/run"
cp -R "$ROOT/eng/audio-proof/linux" "$OUT/p"
# The version is computed here, on the checkout with its history (eng/compute-build-id.sh), and handed to the container's
# build as the -p:Denice* values every CI build gets, so the container (no .git, no git) never computes one.
VERSION_ID=$(GITHUB_OUTPUT='' "$ROOT/eng/compute-build-id.sh" "${DENICE_CHANNEL:-local}") || { echo "run-pass.sh: no version" >&2; exit 2; }
field() { sed -n "s/^$1=//p" <<< "$VERSION_ID"; }
echo "-p:DeniceHeight=$(field height) -p:DenicePatch=$(field patch) -p:DeniceHash=$(field hash) -p:DeniceChannel=$(field channel) -p:DeniceTag=$(field tag) -p:DeniceVersion=$(field version)" >"$OUT/p/version.args"
docker volume create denice-audio-proof-nuget >/dev/null
# The test build builds the browser helper (eng/build-browser-helper.sh), so the container gets this machine's pinned
# Rust, cargo-zigbuild and Zig, read-only, exactly as eng/devsetup.sh installed them (no second pin; CI installs them with
# .github/actions/install-pinned-rust, a developer with `eng/devsetup.sh install rust zig`).
for tool in cargo-zigbuild zig; do
  command -v "$tool" >/dev/null || { echo "run-pass.sh: $tool is not on PATH; run eng/devsetup.sh install rust zig" >&2; exit 2; }
done
TOOL_ARGS=(-v "$(dirname "$(command -v cargo-zigbuild)")":/tools/cargo-bin:ro -v "$(dirname "$(command -v zig)")":/tools/zig:ro
  -v "${RUSTUP_HOME:-$HOME/.rustup}":/tools/rustup:ro)
REF_ARGS=() REF_ENV=""
if [ -n "$REFERENCE" ]; then
  cp "$REFERENCE" "$OUT/media-reference.f32"
  REF_ARGS=(-v "$OUT/media-reference.f32":/ref/media-reference.f32:ro -e DENICE_AUDIO_PROOF_MEDIA_REFERENCE=/ref/media-reference.f32)
  REF_ENV="DENICE_AUDIO_PROOF_MEDIA_REFERENCE=/ref/media-reference.f32"
fi
perl -e 'alarm 2400; exec @ARGV' docker run --rm --shm-size=1g \
  -e DENICE_AUDIO_SERVER=$SERVER -e DENICE_AUDIO_PROOF_BASELINE=$BASELINE -e DENICE_AUDIO_PROOF_CATEGORY=$CATEGORY -e REF_ENV="$REF_ENV" ${REF_ARGS[@]+"${REF_ARGS[@]}"} \
  "${TOOL_ARGS[@]}" -v "$SRC":/src -v "$OUT/run":/out -v "$OUT/p":/p:ro -v denice-audio-proof-nuget:/nuget \
  denice-audio-proof:$PASS bash -c 'chmod 777 /nuget; useradd -m -u 1500 tester; chown -R tester /src; su tester -c "$REF_ENV DENICE_AUDIO_SERVER=$DENICE_AUDIO_SERVER DENICE_AUDIO_PROOF_BASELINE=$DENICE_AUDIO_PROOF_BASELINE DENICE_AUDIO_PROOF_CATEGORY=$DENICE_AUDIO_PROOF_CATEGORY bash /p/inner.sh"'
echo "container exit=$?"
