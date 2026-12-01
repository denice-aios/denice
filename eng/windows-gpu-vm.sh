#!/usr/bin/env bash
# The Windows GPU CI VM (Azure, Standard_NC4as_T4_v3, East US; Tim, 2026-11-30: "option A, a stopped T4 started per job").
# It stays deallocated; CI starts it for the Windows GPU job and deallocates it afterwards. Its persistent self-hosted
# runner (label in the DENICE_WINDOWS_GPU_RUNNER variable) comes online in an auto-logon desktop session at every boot.
#
#   windows-gpu-vm.sh start       stamp the run's start on the VM, start it (retrying transient errors) and wait until its
#                                 guest agent is ready
#   windows-gpu-vm.sh deallocate  deallocate the VM unless another CI run still needs it (ci.yml windows-stop)
#   windows-gpu-vm.sh reap        deallocate the VM if it is running and no CI run needs it (scheduled backstop)
#
# Needs an `az` session (azure/login, OIDC, environment windows-gpu) whose only rights are read, instanceView/read,
# start, deallocate and tags/write on this one VM, and: AZURE_SUBSCRIPTION_ID, VM_RESOURCE_GROUP, VM_NAME, GH_TOKEN
# (actions: read), GITHUB_REPOSITORY, GITHUB_RUN_ID and RUNNER_LABEL (the VM runner's label, variable
# DENICE_WINDOWS_GPU_RUNNER).
set -euo pipefail

: "${AZURE_SUBSCRIPTION_ID:?}" "${VM_RESOURCE_GROUP:?}" "${VM_NAME:?}"
vm_id="/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/$VM_RESOURCE_GROUP/providers/Microsoft.Compute/virtualMachines/$VM_NAME"

power_state() {
  az vm get-instance-view --ids "$vm_id" --query "instanceView.statuses[?starts_with(code, 'PowerState/')].code | [0]" -o tsv
}

# The Azure backstop (Logic App denice-win-gpu-backstop in the VM's resource group, hourly) deallocates the VM once the
# later of its last start and this tag is over 90 minutes old. Every run stamps the tag before starting the VM, so
# back-to-back runs that keep it running (their stops leave it for each other) are never cut off. Only the Tags API is
# used: the role's narrowest write (Microsoft.Resources/tags/write), not virtualMachines/write.
stamp_run_start() {
  local attempt now
  now=$(date -u +%FT%TZ)
  for attempt in 1 2 3 4; do
    if az rest --method patch --url "https://management.azure.com$vm_id/providers/Microsoft.Resources/tags/default?api-version=2021-04-01" \
        --body "{\"operation\":\"Merge\",\"properties\":{\"tags\":{\"denice-ci-last-run-start\":\"$now\"}}}" -o none; then
      echo "Stamped denice-ci-last-run-start=$now on $VM_NAME."
      return 0
    fi
    [[ $attempt -lt 4 ]] || { echo "::error title=Windows GPU VM not stamped::$VM_NAME's denice-ci-last-run-start tag could not be set after $attempt attempts; without it the Azure backstop could deallocate the VM under a later run."; exit 1; }
    sleep $((attempt * 10))
  done
}

start() {
  local attempt output
  stamp_run_start
  for attempt in 1 2 3 4; do
    if output=$(az vm start --ids "$vm_id" 2>&1); then
      echo "Started $VM_NAME (attempt $attempt)."
      break
    fi
    echo "$output" >&2
    # No T4 capacity in East US is not transient: fail clearly. South Central US (same quota) is the documented future
    # fallback; it is not built.
    if grep -qE 'AllocationFailed|ZonalAllocationFailed|OverconstrainedAllocationRequest|SkuNotAvailable' <<<"$output"; then
      echo "::error title=No Azure T4 capacity::$VM_NAME could not be allocated in its region (Azure capacity). Retry later; South Central US is the documented fallback region (not built)."
      exit 1
    fi
    [[ $attempt -lt 4 ]] || { echo "::error title=Windows GPU VM did not start::$VM_NAME did not start after $attempt attempts."; exit 1; }
    sleep $((attempt * 20))
  done
  # The runner starts at auto-logon, shortly after the guest agent reports ready (cold start about 75 s + 35 s).
  local i
  for i in $(seq 1 30); do
    if [[ $(az vm get-instance-view --ids "$vm_id" --query "instanceView.vmAgent.statuses[0].displayStatus" -o tsv) == Ready ]]; then
      echo "Guest agent ready after $((i * 10)) s."
      return 0
    fi
    sleep 10
  done
  echo "::error title=Windows GPU VM not ready::$VM_NAME is running but its guest agent was not ready within 300 s."
  exit 1
}

# The one check both deallocate and reap use: does a CI run other than this one still need the VM? A run needs it while
# any of its jobs that runs on the VM's runner (RUNNER_LABEL) is not completed, and from its windows-start job until
# its windows-stop job completes (which also covers its fixture build, before its VM job is queued). A windows-start
# that began over two hours ago no longer counts (its own stop has had ample time).
needed_by_other_run() {
  : "${GH_TOKEN:?}" "${GITHUB_REPOSITORY:?}" "${GITHUB_RUN_ID:?}" "${RUNNER_LABEL:?}"
  local cutoff status run
  cutoff=$(date -u -d '-2 hours' +%FT%TZ)
  for status in queued in_progress waiting pending requested; do
    for run in $(gh api "repos/$GITHUB_REPOSITORY/actions/runs?status=$status&per_page=100" --jq '.workflow_runs[].id'); do
      [[ $run == "$GITHUB_RUN_ID" ]] && continue
      if gh api --paginate --slurp "repos/$GITHUB_REPOSITORY/actions/runs/$run/jobs?per_page=100" | jq -e --arg cutoff "$cutoff" --arg label "$RUNNER_LABEL" '
          [.[].jobs[]] as $jobs
          | ($jobs | any(.status != "completed" and (.labels | index($label) != null)))
            or (($jobs | any((.name | test("(^|/ )windows-start$")) and (.started_at // "9") > $cutoff and .conclusion != "skipped"))
                and ($jobs | any((.name | test("(^|/ )windows-stop$")) and .status == "completed") | not))' >/dev/null; then
        echo "Run $run still needs $VM_NAME."
        return 0
      fi
    done
  done
  return 1
}

deallocate_vm() {
  az vm deallocate --ids "$vm_id"
  echo "Deallocated $VM_NAME ($(power_state))."
}

deallocate() {
  if needed_by_other_run; then
    echo "Leaving $VM_NAME running for that run; its own windows-stop, the reaper or the nightly shutdown deallocates it."
    return 0
  fi
  deallocate_vm
}

reap() {
  local state
  state=$(power_state)
  echo "$VM_NAME: $state"
  [[ $state == PowerState/running || $state == PowerState/starting ]] || return 0
  needed_by_other_run && return 0
  echo "::warning title=Windows GPU VM reaped::$VM_NAME was running with no CI run needing it; deallocating."
  deallocate_vm
}

case "${1:-}" in
  start) start ;;
  deallocate) deallocate ;;
  reap) reap ;;
  *) echo "usage: $0 start|deallocate|reap" >&2; exit 2 ;;
esac
