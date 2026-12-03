#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Installs the Ubuntu 24.04 system libraries CEF and the desktop need on a Linux test host, plus any extra packages named
# as arguments. Test-host provisioning only: the product installs no system packages. Source: DT_NEEDED of the pinned
# cef.runtime.linux-x64 156.0.15 ELFs plus libSkiaSharp.so, and libraries libcef.so opens at runtime
# (handoff/linux-cef-deps/AUDIT.md). Used by the Linux GPU fixture job and by the hosted Linux test legs.
#
#   install-linux-cef-libraries.sh [extra-package ...]
#   install-linux-cef-libraries.sh --list      prints the list, one package per line, and installs nothing (eng/devsetup.sh
#                                              checks a developer's machine against it)
set -euo pipefail

packages=(
  libasound2t64 libatk1.0-0t64 libatk-bridge2.0-0t64 libatspi2.0-0t64 libcairo2 libcups2t64 libdbus-1-3
  libdrm2 libexpat1 libfontconfig1 libgbm1 libglib2.0-0t64 libnspr4 libnss3 libpango-1.0-0 libudev1
  libx11-6 libx11-xcb1 libxcb1 libxcb-dri3-0 libxcomposite1 libxcursor1 libxdamage1 libxext6 libxfixes3
  libxkbcommon0 libxrandr2 libxshmfence1 libegl1 libgles2 libgl1 libpulse0 libpci3 libicu74
)
if [ "${1:-}" = --list ]; then
  printf '%s\n' "${packages[@]}"
  exit 0
fi

sudo apt-get update -q
sudo apt-get install -y -q --no-install-recommends "${packages[@]}" "$@"
