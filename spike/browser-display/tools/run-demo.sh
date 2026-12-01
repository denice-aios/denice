#!/bin/bash
# SPIKE driver (throwaway): bundles the Debug build as Denice.app (CEF exits with SIGTRAP outside an app bundle) and runs
# the display demo once with the app's own recorder.
# Usage: run-demo.sh <build-output-dir> <out-dir> [--no-demo]
set -u
BUILD="$1"; OUT="$2"; MODE="${3:-}"
HERE="$(cd "$(dirname "$0")/.." && pwd)"
APP="$OUT/app/Denice.app"
WORK="$OUT/work"
mkdir -p "$APP/Contents/MacOS" "$WORK/out"
rsync -a --delete "$BUILD/" "$APP/Contents/MacOS/"
cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>ai.denice.spike.display</string>
<key>CFBundleName</key><string>Denice</string>
<key>CFBundleExecutable</key><string>Denice.Runtime</string>
<key>CFBundlePackageType</key><string>APPL</string>
</dict></plist>
PLIST
rm -rf "$WORK/pages" "$WORK/cef-profile"
cp -R "$HERE/pages" "$WORK/pages"
DEMO="${MODE:-1}"
echo "== run $(date '+%I:%M:%S %p %Z')"
DENICE_SPIKE_DIR="$WORK" DENICE_SPIKE_DEMO=$DEMO env -u DYLD_LIBRARY_PATH "$APP/Contents/MacOS/Denice.Runtime" gui --record "$OUT/display-v2.mp4" > "$WORK/out/app.log" 2>&1 &
PID=$!
echo "pid $PID"
wait $PID; echo "exit $?"
sleep 1
ps -p $PID >/dev/null && echo "process $PID still alive" || echo "process $PID is gone"
echo "== done $(date '+%I:%M:%S %p %Z')"
