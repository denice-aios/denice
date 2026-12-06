#!/usr/bin/env bash
# THROWAWAY (branch probe/unclamped, never merged): runs a command as a launchd job in this user's GUI session with
# ProcessType Interactive, so the command's process tree starts fresh from launchd instead of inheriting the runner's
# QoS clamp (vstest's "eff qos clamp: THREAD_QOS_UTILITY", "eff latency qos: LATENCY_QOS_TIER_3"), as an app started
# from Finder or the Dock does. This shell's environment and working directory are passed on. Waits for the job to end
# and exits with its exit code.
# Usage: eng/qos-probe/run-unclamped.sh <label> <log> -- <command...>
set -euo pipefail
label=$1 log=$2; shift 3
dir=$(mktemp -d)
export -p > "$dir/env.sh"
printf '%q ' "$@" > "$dir/cmd.sh"
cat > "$dir/job.sh" <<JOB
#!/bin/bash
source "$dir/env.sh"
cd "$PWD"
code=0
bash "$dir/cmd.sh" > "$log" 2>&1 || code=\$?
echo "\$code" > "$dir/done"
JOB
chmod +x "$dir/job.sh"
plist="$dir/$label.plist"
cat > "$plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>$label</string>
  <key>ProgramArguments</key><array><string>/bin/bash</string><string>$dir/job.sh</string></array>
  <key>ProcessType</key><string>Interactive</string>
  <key>RunAtLoad</key><true/>
  <key>LaunchOnlyOnce</key><true/>
</dict></plist>
PLIST
domain="gui/$(id -u)"
launchctl bootstrap "$domain" "$plist"
until [ -f "$dir/done" ]; do sleep 2; done
launchctl bootout "$domain/$label" 2> /dev/null || true
exit "$(cat "$dir/done")"
