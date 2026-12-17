#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# `sudo apt-get` for every script and CI step that runs apt at job time, waiting up to 10 minutes for another apt or
# dpkg (unattended-upgrades, the apt-daily timers) to let go of the package lock instead of failing at once. PR #246's
# GPU run 49857624999 attempt 3 failed with "E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process
# 2405 (unattended-upgr)" right after its Linux GPU VM booted. The Linux GPU VMs have automatic updates off
# (eng/setup-linux-gpu-vm.sh); this is the backstop for any other holder.
#
#   apt-get.sh <apt-get arguments ...>
set -euo pipefail

exec sudo apt-get -o DPkg::Lock::Timeout=600 "$@"
