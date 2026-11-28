#!/bin/bash
# Starts DENICE's self-hosted osx-x64 runner on the development Mac (Tim approved 2026-11-28): ephemeral, one job per
# registration, in the logged-in GUI session (CEF and Metal need it). Not a service: it runs only while this script
# runs, and stopping it (Ctrl-C, or eng/mac-runner/remove.sh) ends it. Everything lives in one folder, $DIR.
# Changes nothing else on the Mac. On GitHub it registers one runner at a time, named denice-dev-mac-intel, label
# denice-mac-intel-gpu, which only CI's approved same-repository osx-x64 leg selects.
set -euo pipefail
REPO=denice-aios/denice
DIR="${DENICE_RUNNER_DIR:-$HOME/actions-runner-denice}"
VERSION=2.338.2
SHA=109fff505a34014a7e8d1acb850c33d404811102f572b8fb9788e2fff013cc49   # actions/runner v2.338.2 release notes, osx-x64
[ "$(uname -m)" = x86_64 ] || { echo "start.sh: this runner is the native Intel (osx-x64) leg" >&2; exit 1; }
mkdir -p "$DIR" && cd "$DIR"
if [ ! -x ./run.sh ]; then
  curl -fsSLO "https://github.com/actions/runner/releases/download/v$VERSION/actions-runner-osx-x64-$VERSION.tar.gz"
  echo "$SHA  actions-runner-osx-x64-$VERSION.tar.gz" | shasum -a 256 -c
  tar xzf "actions-runner-osx-x64-$VERSION.tar.gz"
fi
echo $$ > "$DIR/start.pid"
trap 'rm -f "$DIR/start.pid"' EXIT
while :; do
  token=$(gh api -X POST "repos/$REPO/actions/runners/registration-token" --jq .token)
  ./config.sh --unattended --ephemeral --replace --url "https://github.com/$REPO" --token "$token" \
    --name denice-dev-mac-intel --labels denice-mac-intel-gpu --no-default-labels --work _work --disableupdate
  ./run.sh || true                         # returns after one job (ephemeral); the registration is then gone
  rm -rf "$DIR/_work"                      # this runner's own job folder only
done
