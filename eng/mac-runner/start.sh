#!/bin/bash
# Starts DENICE's self-hosted osx-x64 runner on the development Mac (Tim approved 2026-11-28): ephemeral, one job per
# registration, in the logged-in GUI session (CEF and Metal need it). Not a service: it runs only while this script
# runs, and stopping it (Ctrl-C, or eng/mac-runner/remove.sh) ends it. Everything lives in one folder, $DIR.
# Changes nothing else on the Mac. On GitHub it registers one runner at a time, named denice-dev-mac-intel, label
# denice-mac-intel-gpu, which only CI's approved same-repository osx-x64 leg selects.
set -euo pipefail
REPO=denice-aios/denice
DIR="$HOME/actions-runner-denice"   # the one owned folder; eng/mac-runner/remove.sh deletes only this, and only with the marker
MARKER_TEXT="denice self-hosted osx-x64 runner (eng/mac-runner/start.sh)"
# The runner is pinned in eng/dev-tools.json ("actions-runner", and its SHA-256 from the release notes) and comes through
# eng/download-pinned.sh: our copy first, then GitHub, kept only when its SHA-256 is the pin.
repo_root=$(cd "$(dirname "$0")/../.." && pwd -P)
[ "$(uname -m)" = x86_64 ] || { echo "start.sh: this runner is the native Intel (osx-x64) leg" >&2; exit 1; }
case "$HOME" in /*) ;; *) echo "start.sh: HOME must be an absolute path" >&2; exit 1 ;; esac
if [ -e "$DIR" ] || [ -L "$DIR" ]; then
  [ -d "$DIR" ] && [ ! -L "$DIR" ] && [ -f "$DIR/.denice-runner-owned" ] && [ ! -L "$DIR/.denice-runner-owned" ] \
    || { echo "start.sh: $DIR exists and is not this runner's folder; leaving it alone" >&2; exit 1; }
else
  mkdir "$DIR"
  printf '%s\n%s\n' "$MARKER_TEXT" "$(cd "$DIR" && pwd -P)" > "$DIR/.denice-runner-owned"
fi
cd "$DIR"
if [ ! -x ./run.sh ]; then
  bash "$repo_root/eng/download-pinned.sh" --tool actions-runner-osx-x64 actions-runner.tar.gz
  tar xzf actions-runner.tar.gz
fi
# Jobs must not read the Mac user's shell startup files. BASH_ENV (and ENV for sh) would make every non-interactive
# bash a job starts source them: run 46280373774 job 141400990740 got "Now using node v22.16.0 (npm v10.9.2)" from the
# user's ~/.bash_env inside a captured path. The runner, and so every job, starts without them. The files are unchanged.
unset BASH_ENV ENV
echo $$ > "$DIR/start.pid"
trap 'rm -f "$DIR/start.pid"' EXIT
while :; do
  # A registration left by a runner stopped while idle (no job taken yet) is still valid for its one job; reuse it.
  if [ ! -f .runner ]; then
    token=$(gh api -X POST "repos/$REPO/actions/runners/registration-token" --jq .token)
    ./config.sh --unattended --ephemeral --replace --url "https://github.com/$REPO" --token "$token" \
      --name denice-dev-mac-intel --labels denice-mac-intel-gpu --no-default-labels --work _work --disableupdate
  fi
  ./run.sh || true                         # returns after one job (ephemeral); the registration is then gone
  # Still configured after run.sh returned: GitHub deleted this registration (an idle one expires once its runner has
  # been offline), so the listener can never connect with it. Drop only this runner's local registration files and
  # register again on the next pass.
  if [ -f .runner ]; then rm -f -- .runner .credentials .credentials_rsaparams; fi
  rm -rf -- "$DIR/_work"                   # this runner's own job folder only
done
