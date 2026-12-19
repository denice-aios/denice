#!/usr/bin/env bash
# Finds the approved hardware coverage for ONE target and ONE exact source tree, validates where it came from and that
# every required fixture passed, and extracts it to <out-dir>. Absent or untrusted -> nothing extracted, and
# eng/coverage-gate.sh gates the per-OS implementation on its ordinary coverage alone. Never pools across targets: the
# artifact name, its binding.json and the gate all carry the target.
#
# Hardware coverage exists only where a GPU runner exists (.github/workflows/desktop-capability.yml): win-x64 and
# linux-x64. For every other target this prints that and extracts nothing.
#
# Approved sources, all from this repository: the label path (gpu-first-proof.yml on pull_request, job gpu-proof), a
# manual dispatch of desktop-capability.yml, and the calling ci.yml run itself (CURRENT_RUN_ID), whose gpu-windows /
# gpu-linux job built and tested the same tree for the same target. The current run is tried first.
#
# Usage: eng/find-hardware-coverage.sh <rid> <tree-sha> <out-dir>   (needs GH_TOKEN with actions:read and REPOSITORY;
#        optional CURRENT_RUN_ID, the ci.yml run calling it)
set -euo pipefail
[ "$#" -eq 3 ] || { echo "usage: eng/find-hardware-coverage.sh <rid> <tree-sha> <out-dir>" >&2; exit 2; }
target=$1 tree=$2 out=$3
[[ $tree =~ ^[0-9a-f]{40}$ ]] || { echo "invalid tree sha '$tree'" >&2; exit 2; }
current=${CURRENT_RUN_ID:-}
[[ -z $current || $current =~ ^[0-9]+$ ]] || { echo "invalid CURRENT_RUN_ID '$current'" >&2; exit 2; }
case "$target" in
  win-x64) job=windows ci_job=gpu-windows ;;
  linux-x64) job=linux ci_job=gpu-linux ;;
  osx-arm64|osx-x64|win-arm64|linux-arm64)
    echo "find-hardware-coverage: no GPU runner produces hardware coverage for $target; nothing to find." >&2
    exit 0 ;;
  *) echo "unknown target '$target'" >&2; exit 2 ;;
esac
: "${REPOSITORY:?REPOSITORY is required}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
name="hardware-coverage-$target-$tree"
repo_id=$(gh api "repos/$REPOSITORY" --jq .id)
unexpired='[.artifacts[] | select(.expired == false and .workflow_run.head_repository_id == $rid)]'
runs=()
# The calling run's own artifact (uploaded by its gpu-windows / gpu-linux job, which the coverage job waits for).
if [ -n "$current" ]; then
  gh api "repos/$REPOSITORY/actions/runs/$current/artifacts?name=$name&per_page=100" > "$work/current.json"
  jq -e --argjson rid "$repo_id" "$unexpired | length >= 1" "$work/current.json" >/dev/null && runs+=("$current")
fi
gh api "repos/$REPOSITORY/actions/artifacts?name=$name&per_page=100" > "$work/artifacts.json"
while read -r run; do [[ $run == "$current" ]] || runs+=("$run"); done < <(jq -r --argjson rid "$repo_id" \
  "$unexpired | sort_by(.created_at) | reverse | .[].workflow_run.id" "$work/artifacts.json")
for run in ${runs[@]+"${runs[@]}"}; do
  gh api "repos/$REPOSITORY/actions/runs/$run" > "$work/run.json"
  # Only the approved label path (gpu-first-proof.yml, job gpu-proof), a manual dispatch of desktop-capability.yml, or
  # the calling ci.yml run itself (job gpu-windows / gpu-linux), from this repository.
  jq -e --arg r "$REPOSITORY" --arg current "$current" '.repository.full_name == $r and .head_repository.full_name == $r and
        ((.path == ".github/workflows/gpu-first-proof.yml" and .event == "pull_request") or
         (.path == ".github/workflows/desktop-capability.yml" and .event == "workflow_dispatch") or
         (.path == ".github/workflows/ci.yml" and $current != "" and (.id | tostring) == $current))' "$work/run.json" >/dev/null || continue
  case "$(jq -r .path "$work/run.json")" in
    .github/workflows/gpu-first-proof.yml) job_name="gpu-proof / $job" ;;
    .github/workflows/ci.yml) job_name="$ci_job / $job" ;;
    *) job_name=$job ;;
  esac
  gh api --paginate --slurp "repos/$REPOSITORY/actions/runs/$run/jobs?per_page=100" \
    | jq -e --arg j "$job_name" '[.[].jobs[] | select(.name == $j and .conclusion == "success")] | length >= 1' >/dev/null || continue
  rm -rf "$out"
  gh run download "$run" --repo "$REPOSITORY" -n "$name" -D "$out"
  jq -e --arg t "$tree" --arg target "$target" '.tree_sha == $t and .target == $target' "$out/binding.json" >/dev/null || { rm -rf "$out"; continue; }
  # Re-run the SAME validators the GPU job used (one definition of "every required fixture passed").
  if [[ $target == linux-x64 ]]; then
    bash eng/run-linux-desktop-smoke.sh --fixture-results "$out" || { rm -rf "$out"; continue; }
  else
    pwsh -NoProfile -Command ". ./eng/windows/read-sandbox-result.ps1; Read-DeniceHardwareFixtureResult -OutputDirectory '$out' | Out-Null" || { rm -rf "$out"; continue; }
  fi
  echo "find-hardware-coverage: $target hardware coverage from GPU run $run, tree $tree." >&2
  [ -z "${GITHUB_STEP_SUMMARY:-}" ] || echo "Hardware coverage for $target: GPU run $run, tree $tree." >> "$GITHUB_STEP_SUMMARY"
  exit 0
done
echo "find-hardware-coverage: no approved $target hardware coverage for tree $tree." >&2
