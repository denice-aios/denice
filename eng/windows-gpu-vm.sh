#!/usr/bin/env bash
# The Windows GPU CI VM (Azure, Standard_NC4as_T4_v3, East US; Tim, 2026-11-30: "option A, a stopped T4 started per job").
# It stays deallocated; CI starts it for the Windows GPU job and deallocates it afterwards. Its persistent self-hosted
# runner (label in the DENICE_WINDOWS_GPU_RUNNER variable) comes online in an auto-logon desktop session at every boot.
#
#   windows-gpu-vm.sh start       start the VM (retrying transient errors) and wait until its guest agent is ready
#   windows-gpu-vm.sh deallocate  deallocate the VM (no charge for compute while deallocated)
#   windows-gpu-vm.sh reap        deallocate the VM if it is running and no CI run owns it (scheduled backstop)
#
# Needs an `az` session (azure/login, OIDC, environment windows-gpu) whose only rights are read, instanceView/read,
# start and deallocate on this one VM, and: AZURE_SUBSCRIPTION_ID, VM_RESOURCE_GROUP, VM_NAME. `reap` also needs GH_TOKEN
# (actions: read) and GITHUB_REPOSITORY.
set -euo pipefail

: "${AZURE_SUBSCRIPTION_ID:?}" "${VM_RESOURCE_GROUP:?}" "${VM_NAME:?}"
vm_id="/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/$VM_RESOURCE_GROUP/providers/Microsoft.Compute/virtualMachines/$VM_NAME"

power_state() {
  az vm get-instance-view --ids "$vm_id" --query "instanceView.statuses[?starts_with(code, 'PowerState/')].code | [0]" -o tsv
}

start() {
  local attempt output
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

deallocate() {
  az vm deallocate --ids "$vm_id"
  echo "Deallocated $VM_NAME ($(power_state))."
}

# A CI run owns the VM from its windows-start job until its windows-stop job completes. A run whose windows-start began
# over two hours ago no longer counts (its own stop has had ample time; a job stuck queued must not hold the VM forever).
reap() {
  : "${GH_TOKEN:?}" "${GITHUB_REPOSITORY:?}"
  local state
  state=$(power_state)
  echo "$VM_NAME: $state"
  [[ $state == PowerState/running || $state == PowerState/starting ]] || return 0
  local cutoff run owned=0
  cutoff=$(date -u -d '-2 hours' +%FT%TZ)
  for status in queued in_progress waiting; do
    for run in $(gh api "repos/$GITHUB_REPOSITORY/actions/runs?status=$status&per_page=100" --jq '.workflow_runs[].id'); do
      if gh api --paginate --slurp "repos/$GITHUB_REPOSITORY/actions/runs/$run/jobs?per_page=100" | jq -e --arg cutoff "$cutoff" '
          [.[].jobs[]] as $jobs
          | ($jobs | any((.name | test("(^|/ )windows-start$")) and (.started_at // "9") > $cutoff and .conclusion != "skipped"))
            and ($jobs | any((.name | test("(^|/ )windows-stop$")) and .status == "completed") | not)' >/dev/null; then
        echo "Run $run owns $VM_NAME; leaving it running."
        owned=1
      fi
    done
  done
  [[ $owned == 1 ]] && return 0
  echo "::warning title=Windows GPU VM reaped::$VM_NAME was running with no CI run owning it; deallocating."
  deallocate
}

case "${1:-}" in
  start) start ;;
  deallocate) deallocate ;;
  reap) reap ;;
  *) echo "usage: $0 start|deallocate|reap" >&2; exit 2 ;;
esac
