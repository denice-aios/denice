#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Starts a user PulseAudio with only a null sink for the Linux CEF fixtures (test host only; nothing reaches a device) and
# exports PULSE_SERVER to the following GitHub Actions steps. With no sound server, Chromium falls back to ALSA, finds no
# card and uses its own fake output, so no page audio reaches DENICE (GPU run 46222042496); a null sink gives Chromium its
# Pulse path, which DENICE redirects (as the L2 containers do).
#
# The null sink takes norewinds=1. Without it the sink renders up to two seconds ahead (module-null-sink's BLOCK_USEC) and
# its timer is not re-armed when a stream connects, so DENICE's mixer stream got its first write requests and then none for
# about two seconds: no mixer cycles, so the recording had no audio or silence and its muxer held the video back (the boot
# show's logo beat was dropped from the Linux diagnostics video). With norewinds the sink renders at most 50 ms ahead
# (BLOCK_USEC_NOREWINDS) and pulls steadily, as a device sink does; a sink that only discards audio never needs a rewind.
#
#   start-linux-pulse-null-sink.sh <evidence-dir>
set -euo pipefail

evidence="$1"
mkdir -p "$evidence"
# The Linux GPU VMs have them already (eng/setup-linux-gpu-vm.sh); a hosted runner installs them.
if command -v pulseaudio > /dev/null && command -v pactl > /dev/null; then
  echo "pulseaudio and pactl are installed: $(command -v pulseaudio) $(command -v pactl)" > "$evidence/pulseaudio-install.txt"
else
  bash "$(dirname "${BASH_SOURCE[0]}")/apt-get.sh" install -y --no-install-recommends pulseaudio pulseaudio-utils > "$evidence/pulseaudio-install.txt" 2>&1
fi
runtime="$RUNNER_TEMP/pulse"
mkdir -p "$runtime"
PULSE_RUNTIME_PATH="$runtime" pulseaudio --daemonize=yes --exit-idle-time=-1 --disallow-exit -n \
  --load="module-native-protocol-unix socket=$runtime/native auth-anonymous=1" \
  --load="module-null-sink sink_name=denice_null norewinds=1" --load="module-always-sink" --log-target="file:$PWD/$evidence/pulseaudio.log"
for _ in $(seq 1 20); do PULSE_SERVER="unix:$runtime/native" pactl info > /dev/null 2>&1 && break; sleep 0.5; done
PULSE_SERVER="unix:$runtime/native" pactl set-default-sink denice_null
PULSE_SERVER="unix:$runtime/native" pactl info | tee "$evidence/pactl-info.txt"
echo "PULSE_SERVER=unix:$runtime/native" >> "$GITHUB_ENV"
