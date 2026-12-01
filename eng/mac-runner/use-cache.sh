#!/bin/bash
# The Intel leg's tool-cache step (ci.yml): verify or refill the cache with eng/mac-runner/cache.sh and hand its paths to
# the job. Usage: use-cache.sh RUNNER_TEMP PATH_FILE ENV_FILE (the job's GITHUB_PATH and GITHUB_ENV).
# cache.sh runs without BASH_ENV and ENV, so no shell startup file (the Mac user's ~/.bash_env, for one) can run or print
# into the captured paths (run 46280373774 job 141400990740: "Now using node v22.16.0 (npm v10.9.2)" ended up in the
# cache path). Every captured value must be one absolute path; anything else stops the job.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd -P)
[[ $# -eq 3 ]] || { echo "usage: use-cache.sh RUNNER_TEMP PATH_FILE ENV_FILE" >&2; exit 2; }
run() { env -u BASH_ENV -u ENV bash "$here/cache.sh" "$@"; }
one_path() {
  [[ "$2" == /* && "$2" != *$'\n'* && "$2" != *$'\r'* ]] || { echo "use-cache.sh: cache.sh $1 printed '$2', not one absolute path" >&2; exit 1; }
  printf '%s' "$2"
}
cache=$(one_path root "$(run root "$1")")
sdk=$(one_path dotnet "$(run dotnet "$cache")")
rust=$(one_path rust "$(run rust "$cache")")
nuget=$(one_path nuget "$(run nuget "$cache")")
printf '%s\n%s\n' "$sdk" "$rust" >> "$2"
printf 'DOTNET_ROOT=%s\nNUGET_PACKAGES=%s\nRUSTUP_HOME=%s\nCARGO_HOME=%s\n' "$sdk" "$nuget" "$cache/rustup" "$1/cargo" >> "$3"
"$sdk/dotnet" --version
