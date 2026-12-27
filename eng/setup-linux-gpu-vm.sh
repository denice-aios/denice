#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Sets up a Linux GPU CI VM (eng/gpu-vm.sh) once, so its CI jobs install nothing that can fail at job time. Run as root
# on the VM, e.g. from a Mac with `az` rights on the VM:
#
#   az vm run-command invoke -g DENICE-CI-GPU -n <vm> --command-id RunShellScript --scripts @eng/setup-linux-gpu-vm.sh
#
#   setup-linux-gpu-vm.sh          sets the VM up (idempotent: a VM already set up is left as it is)
#   setup-linux-gpu-vm.sh --list   prints the test tools' packages, one per line, and changes nothing (the GPU job
#                                  checks its VM has them)
#
# 1. Automatic updates off: unattended-upgrades and the apt-daily / apt-daily-upgrade timers are stopped, disabled and
#    masked, and apt's periodic runs are set to 0, so nothing changes packages under the tests or holds the package lock
#    when a job starts. PR #246's GPU run 49857624999 attempt 3: "E: Could not get lock /var/lib/dpkg/lock-frontend. It
#    is held by process 2405 (unattended-upgr)" right after the VM booted, and Denice then had no X11 session.
# 2. The test tools, test host only (the product installs no system packages): pulseaudio and pulseaudio-utils for the
#    null sink (eng/start-linux-pulse-null-sink.sh), gdb for native crash backtraces, and ffmpeg, which decodes the Linux
#    --recording.outputPath GPU case's AAC to check its audio content (Denice's bundled FFmpeg has no decoders).
#
# The last line is "setup-linux-gpu-vm: ready" only when every tool is there and every automatic update is off.
set -euo pipefail

tools=(pulseaudio pulseaudio-utils gdb ffmpeg)
if [[ ${1:-} == --list ]]; then
  printf '%s\n' "${tools[@]}"
  exit 0
fi
[[ $(id -u) == 0 ]] || { echo 'setup-linux-gpu-vm: run as root' >&2; exit 1; }
say() { echo "setup-linux-gpu-vm: $*"; }

units=(apt-daily.timer apt-daily-upgrade.timer apt-daily.service apt-daily-upgrade.service unattended-upgrades.service)
for unit in "${units[@]}"; do
  systemctl stop "$unit" 2>/dev/null || true
  systemctl disable "$unit" 2>/dev/null || true
  systemctl mask "$unit"
  # An upgrade stopped here leaves its service "failed"; it is stopped either way.
  systemctl reset-failed "$unit" 2>/dev/null || true
done
cat > /etc/apt/apt.conf.d/20auto-upgrades <<'APT'
// Denice Linux GPU CI VM (eng/setup-linux-gpu-vm.sh): no automatic updates; nothing changes packages under the tests.
APT::Periodic::Update-Package-Lists "0";
APT::Periodic::Unattended-Upgrade "0";
APT
say "automatic updates off: ${units[*]} masked; /etc/apt/apt.conf.d/20auto-upgrades sets apt's periodic runs to 0"
# Stopping an upgrade that was running can leave packages half configured; finish them.
if [[ -n $(dpkg --audit 2>/dev/null) ]]; then
  say 'finishing packages an interrupted upgrade left half configured'
  DEBIAN_FRONTEND=noninteractive dpkg --configure -a
fi

missing=()
for package in "${tools[@]}"; do
  [[ $(dpkg-query -W -f='${db:Status-Status}' "$package" 2>/dev/null) == installed ]] || missing+=("$package")
done
if ((${#missing[@]})); then
  say "installing ${missing[*]}"
  # Waits for an apt or dpkg that was already running (e.g. an unattended upgrade begun at boot) to finish.
  apt=(apt-get -o DPkg::Lock::Timeout=600)
  export DEBIAN_FRONTEND=noninteractive
  "${apt[@]}" update -q
  "${apt[@]}" install -y -q --no-install-recommends "${missing[@]}"
else
  say "the test tools are already installed"
fi

failed=0
for package in "${tools[@]}"; do
  status=$(dpkg-query -W -f='${db:Status-Status} ${Version}' "$package" 2>/dev/null || true)
  say "package $package: ${status:-not installed}"
  [[ $status == installed* ]] || failed=1
done
for unit in "${units[@]}"; do
  state="$(systemctl is-enabled "$unit" 2>/dev/null || true) $(systemctl is-active "$unit" 2>/dev/null || true)"
  say "unit $unit: $state"
  [[ $state == masked* && $state != *' active' ]] || failed=1
done
((failed == 0)) || { say 'NOT ready (above)'; exit 1; }
say ready
