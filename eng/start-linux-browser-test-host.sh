#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Prepares a hosted Linux test leg, which has no GPU, for the CEF fixtures that run with software graphics
# (Category=SoftwareGraphics): the CEF system libraries, Mesa's software EGL/GL (llvmpipe) for the fixtures' EGL window,
# an Xvfb display, and a PulseAudio null sink. Exports DISPLAY and PULSE_SERVER to the following GitHub Actions steps.
# Test-host provisioning only: the product installs nothing. The GPU fixture job uses its NVIDIA Xorg instead.
#
#   start-linux-browser-test-host.sh <evidence-dir>
set -euo pipefail

evidence="$1"
mkdir -p "$evidence"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
bash "$script_dir/install-linux-cef-libraries.sh" xvfb libegl-mesa0 libgl1-mesa-dri 2>&1 | tee "$evidence/apt-browser-test-host.txt"
bash "$script_dir/start-linux-pulse-null-sink.sh" "$evidence"

display=99
Xvfb ":$display" -screen 0 1280x1024x24 -nolisten tcp > "$evidence/xvfb.log" 2>&1 &
for _ in $(seq 1 40); do [ -S "/tmp/.X11-unix/X$display" ] && break; sleep 0.25; done
[ -S "/tmp/.X11-unix/X$display" ] || { echo "::error::Xvfb :$display did not start (log in $evidence/xvfb.log)"; cat "$evidence/xvfb.log"; exit 1; }
echo "DISPLAY=:$display" >> "$GITHUB_ENV"
