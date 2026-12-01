#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Starts a user PulseAudio with only a null sink for the Linux CEF fixtures (test host only; nothing reaches a device) and
# exports PULSE_SERVER to the following GitHub Actions steps. With no sound server, Chromium falls back to ALSA, finds no
# card and uses its own fake output, so no page audio reaches DENICE (GPU run 46222042496); a null sink gives Chromium its
# Pulse path, which DENICE redirects (as the L2 containers do).
#
#   start-linux-pulse-null-sink.sh <evidence-dir>
set -euo pipefail

evidence="$1"
mkdir -p "$evidence"
sudo apt-get install -y --no-install-recommends pulseaudio pulseaudio-utils > "$evidence/pulseaudio-install.txt" 2>&1
runtime="$RUNNER_TEMP/pulse"
mkdir -p "$runtime"
PULSE_RUNTIME_PATH="$runtime" pulseaudio --daemonize=yes --exit-idle-time=-1 --disallow-exit -n \
  --load="module-native-protocol-unix socket=$runtime/native auth-anonymous=1" \
  --load="module-null-sink sink_name=denice_null" --load="module-always-sink" --log-target="file:$PWD/$evidence/pulseaudio.log"
for _ in $(seq 1 20); do PULSE_SERVER="unix:$runtime/native" pactl info > /dev/null 2>&1 && break; sleep 0.5; done
PULSE_SERVER="unix:$runtime/native" pactl set-default-sink denice_null
PULSE_SERVER="unix:$runtime/native" pactl info | tee "$evidence/pactl-info.txt"
echo "PULSE_SERVER=unix:$runtime/native" >> "$GITHUB_ENV"
