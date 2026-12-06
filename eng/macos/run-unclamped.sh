#!/usr/bin/env bash
# Runs a command at the priority a user-launched app gets, not the CI runner's. A process the runner starts inherits its
# QoS clamp (taskinfo: "eff qos clamp: THREAD_QOS_UTILITY", "eff latency qos: LATENCY_QOS_TIER_3"), which coalesces
# timers 80-150 ms late (issue #195). This starts the command as a launchd job in this user's GUI session with
# ProcessType Interactive, so its whole process tree starts fresh from launchd, as an app opened from Finder or the Dock
# does; probe run 47637379858 measured that tree with no clamp and Denice at latency tier 0.
# The command gets this shell's environment and working directory, its output streams into this script's output, and
# this script exits with its exit code. Stopping this script stops the job.
# Usage: eng/macos/run-unclamped.sh <command...>
set -euo pipefail
[ $# -gt 0 ] || { echo "usage: $0 <command...>" >&2; exit 2; }
dir=$(mktemp -d)
label="ai.denice.unclamped.$$.$(basename "$dir")"
domain="gui/$(id -u)"
export -p > "$dir/env.sh"
printf '%q ' "$@" > "$dir/cmd.sh"
: > "$dir/out.log"
cat > "$dir/job.sh" <<JOB
#!/bin/bash
source "$dir/env.sh"
cd "$PWD"
code=0
bash "$dir/cmd.sh" >> "$dir/out.log" 2>&1 < /dev/null || code=\$?
echo "\$code" > "$dir/done.tmp"
mv "$dir/done.tmp" "$dir/done"
JOB
cat > "$dir/job.plist" <<PLIST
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
tail -n +1 -f "$dir/out.log" &
tail=$!
trap 'launchctl bootout "$domain/$label" 2> /dev/null || true; kill "$tail" 2> /dev/null || true' EXIT
launchctl bootstrap "$domain" "$dir/job.plist"
until [ -f "$dir/done" ]; do sleep 1; done
sleep 1
exit "$(cat "$dir/done")"
