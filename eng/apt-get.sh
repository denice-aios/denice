#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# `sudo apt-get` for every script and CI step that runs apt at job time, waiting up to 10 minutes for another apt or
# dpkg (unattended-upgrades, the apt-daily timers) to let go of the package lock instead of failing at once. PR #246's
# GPU run 49857624999 attempt 3 failed with "E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process
# 2405 (unattended-upgr)" right after its Linux GPU VM booted. The Linux GPU VMs have automatic updates off
# (eng/setup-linux-gpu-vm.sh); this is the backstop for any other holder.
#
# DPkg::Lock::Timeout covers dpkg's locks only. `apt-get update` takes the package lists' lock
# (/var/lib/apt/lists/lock) without any wait (apt 2.7, Ubuntu 24.04: pkgAcquire::GetLock), so a run that fails on that
# lock is tried again every 10 seconds within the same 10 minutes.
#
#   apt-get.sh <apt-get arguments ...>
set -euo pipefail

wait_seconds=600
deadline=$((SECONDS + wait_seconds))
errors=$(mktemp)
trap 'rm -f "$errors"' EXIT
while :; do
  status=0
  # apt's own error output still reaches stderr; a copy is kept to tell the lists' lock from other failures.
  { sudo apt-get -o DPkg::Lock::Timeout=$wait_seconds "$@" 2>&1 1>&3 3>&- | tee "$errors" >&2; } 3>&1 || status=$?
  if ((status == 0)); then exit 0; fi
  if ! grep -q '/var/lib/apt/lists/lock' "$errors" || ((SECONDS + 10 > deadline)); then exit "$status"; fi
  echo "apt-get.sh: the package lists' lock is held; trying again in 10 seconds" >&2
  sleep 10
done
