#!/usr/bin/env bash
# The GPU CI VMs (Azure, Standard_NC4as_T4_v3; Tim, 2026-11-30: "option A, a stopped T4 started per job"), for one OS
# (GPU_VM_OS: windows or linux): one VM per region with approved T4 quota, listed in the order CI tries them in that OS's
# VM-names variable. Windows (DENICE_WINDOWS_GPU_VM_NAMES) tries East US, Central US, South Central US, West US 3; Linux
# (DENICE_LINUX_GPU_VM_NAMES; Tim, 2026-12-08: "SET linux up exactly like windows but have it go in revers order on the
# regions") tries West US, West US 3, South Central US, Central US, East US, so the two OSes start in different regions.
# Each Linux VM is a copy of denice-linux-gpu-westus. They stay deallocated; CI starts the first one Azure has capacity
# for and deallocates them all afterwards. Each runs a persistent self-hosted runner named after its VM, all of one OS
# with the one label in RUNNER_LABEL (DENICE_WINDOWS_GPU_RUNNER or DENICE_LINUX_GPU_RUNNER), that comes online at every
# boot (Windows: in an auto-logon desktop session; Linux: as a systemd service).
#
#   gpu-vm.sh start       for each VM in order: stamp the run's start on it and start it (retrying transient errors);
#                         when its region has no capacity, move to the next. Wait until the started VM's guest agent is
#                         ready; on Windows, give it its sound device (eng/windows/virtual-audio.ps1, as SYSTEM through
#                         the VM's run command; Linux CI starts its own PulseAudio null sink). Report it (notice, step
#                         summary, outputs vm-name and runner-name)
#   gpu-vm.sh deallocate  deallocate every VM that is not deallocated, unless another CI run still needs them
#                         (gpu-vm.yml, the <os>-stop job)
#   gpu-vm.sh reap        the same, with a warning for each VM it deallocates (scheduled backstop)
#
# Needs an `az` session (azure/login, OIDC, environment windows-gpu) whose only rights are read, instanceView/read,
# start, deallocate, runCommand and tags/write on these VMs (role "Denice CI GPU VM operator"), and: GPU_VM_OS,
# AZURE_SUBSCRIPTION_ID, VM_RESOURCE_GROUP, VM_NAMES (space separated, in order), GH_TOKEN (actions: read),
# GITHUB_REPOSITORY, GITHUB_RUN_ID and RUNNER_LABEL; start also writes GITHUB_OUTPUT and GITHUB_STEP_SUMMARY.
set -euo pipefail

: "${GPU_VM_OS:?}" "${AZURE_SUBSCRIPTION_ID:?}" "${VM_RESOURCE_GROUP:?}" "${VM_NAMES:?}"
read -r -a vms <<<"$VM_NAMES"
case "$GPU_VM_OS" in
  windows) os_title=Windows ;;
  linux) os_title=Linux ;;
  *) echo "GPU_VM_OS must be windows or linux, not '$GPU_VM_OS'." >&2; exit 2 ;;
esac

vm_id() {
  echo "/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/$VM_RESOURCE_GROUP/providers/Microsoft.Compute/virtualMachines/$1"
}

power_state() {
  az vm get-instance-view --ids "$(vm_id "$1")" --query "instanceView.statuses[?starts_with(code, 'PowerState/')].code | [0]" -o tsv
}

# The Azure backstop (Logic App denice-win-gpu-backstop in the VMs' resource group, hourly) deallocates each VM once the
# later of its last start and this tag is over 90 minutes old. Every run stamps the tag before starting a VM, so
# back-to-back runs that keep it running (their stops leave it for each other) are never cut off. Only the Tags API is
# used: the role's narrowest write (Microsoft.Resources/tags/write), not virtualMachines/write.
stamp_run_start() {
  local vm=$1 attempt now
  now=$(date -u +%FT%TZ)
  for attempt in 1 2 3 4; do
    if az rest --method patch --url "https://management.azure.com$(vm_id "$vm")/providers/Microsoft.Resources/tags/default?api-version=2021-04-01" \
        --body "{\"operation\":\"Merge\",\"properties\":{\"tags\":{\"denice-ci-last-run-start\":\"$now\"}}}" -o none; then
      echo "Stamped denice-ci-last-run-start=$now on $vm."
      return 0
    fi
    [[ $attempt -lt 4 ]] || { echo "::error title=$os_title GPU VM not stamped::$vm's denice-ci-last-run-start tag could not be set after $attempt attempts; without it the Azure backstop could deallocate the VM under a later run."; exit 1; }
    sleep $((attempt * 10))
  done
}

# Starts one VM. Returns 0 once it started and 1 when its region has no T4 capacity (the one failure start moves past);
# anything else fails the step.
start_vm() {
  local vm=$1 attempt output
  for attempt in 1 2 3 4; do
    if output=$(az vm start --ids "$(vm_id "$vm")" 2>&1); then
      echo "Started $vm (attempt $attempt)."
      return 0
    fi
    echo "$output" >&2
    # No T4 capacity in a region is not transient: move to the next region.
    if grep -qE 'AllocationFailed|ZonalAllocationFailed|OverconstrainedAllocationRequest|SkuNotAvailable' <<<"$output"; then
      echo "::warning title=No Azure T4 capacity::$vm could not be allocated in its region (Azure capacity); trying the next region."
      return 1
    fi
    [[ $attempt -lt 4 ]] || { echo "::error title=$os_title GPU VM did not start::$vm did not start after $attempt attempts."; exit 1; }
    sleep $((attempt * 20))
  done
}

# The runner starts shortly after the guest agent reports ready (Windows, at auto-logon: cold start about 75 s + 35 s).
wait_ready() {
  local vm=$1 i
  for i in $(seq 1 30); do
    if [[ $(az vm get-instance-view --ids "$(vm_id "$vm")" --query "instanceView.vmAgent.statuses[0].displayStatus" -o tsv) == Ready ]]; then
      echo "Guest agent ready after $((i * 10)) s."
      return 0
    fi
    sleep 10
  done
  echo "::error title=$os_title GPU VM not ready::$vm is running but its guest agent was not ready within 300 s."
  exit 1
}

# Gives the started VM its sound device (eng/windows/virtual-audio.ps1), run as SYSTEM through the VM's run command, so
# the runner never needs administrator rights; idempotent. Its output goes to the log and the step summary.
setup_audio() {
  local vm=$1 message
  message=$(az vm run-command invoke --ids "$(vm_id "$vm")" --command-id RunPowerShellScript \
    --scripts "@$(dirname "${BASH_SOURCE[0]}")/windows/virtual-audio.ps1" --query 'value[].message' -o tsv)
  echo "$message"
  { echo "Sound device on \`$vm\` (eng/windows/virtual-audio.ps1):"; echo '```'; echo "$message"; echo '```'; } >>"$GITHUB_STEP_SUMMARY"
  grep -q '^virtual-audio: ready' <<<"$message" || { echo "::error title=Windows GPU VM has no sound device::eng/windows/virtual-audio.ps1 did not finish on $vm; see its output above."; exit 1; }
}

start() {
  : "${GITHUB_OUTPUT:?}" "${GITHUB_STEP_SUMMARY:?}" "${RUNNER_LABEL:?}"
  local vm region
  for vm in "${vms[@]}"; do
    stamp_run_start "$vm"
    start_vm "$vm" || continue
    wait_ready "$vm"
    [[ $GPU_VM_OS != windows ]] || setup_audio "$vm"
    region=$(az vm show --ids "$(vm_id "$vm")" --query location -o tsv)
    # Each VM's runner is named after the VM.
    echo "::notice title=$os_title GPU VM::$vm ($region) is running; its runner is $vm (label $RUNNER_LABEL)."
    echo "$os_title GPU VM: \`$vm\` ($region), runner \`$vm\`." >>"$GITHUB_STEP_SUMMARY"
    printf 'vm-name=%s\nrunner-name=%s\n' "$vm" "$vm" >>"$GITHUB_OUTPUT"
    return 0
  done
  echo "::error title=No Azure T4 capacity::None of the $os_title GPU VMs (${vms[*]}) could be allocated: no Azure capacity in any of their regions. Retry later."
  exit 1
}

# The one check deallocate and reap use: does a CI run other than this one still need the VMs? All their runners share
# one label, so a run's job can be on any of them. A run needs them while any of its jobs that runs on that label
# (RUNNER_LABEL) is not completed, and from its <os>-start job until its <os>-stop job completes (which also covers
# its fixture build, before its VM job is queued). An <os>-start that began over two hours ago no longer counts
# (its own stop has had ample time).
needed_by_other_run() {
  : "${GH_TOKEN:?}" "${GITHUB_REPOSITORY:?}" "${GITHUB_RUN_ID:?}" "${RUNNER_LABEL:?}"
  local cutoff status run
  cutoff=$(date -u -d '-2 hours' +%FT%TZ)
  for status in queued in_progress waiting pending requested; do
    for run in $(gh api "repos/$GITHUB_REPOSITORY/actions/runs?status=$status&per_page=100" --jq '.workflow_runs[].id'); do
      [[ $run == "$GITHUB_RUN_ID" ]] && continue
      if gh api --paginate --slurp "repos/$GITHUB_REPOSITORY/actions/runs/$run/jobs?per_page=100" | jq -e --arg cutoff "$cutoff" --arg label "$RUNNER_LABEL" --arg start "(^|/ )$GPU_VM_OS-start\$" --arg stop "(^|/ )$GPU_VM_OS-stop\$" '
          [.[].jobs[]] as $jobs
          | ($jobs | any(.status != "completed" and (.labels | index($label) != null)))
            or (($jobs | any((.name | test($start)) and (.started_at // "9") > $cutoff and .conclusion != "skipped"))
                and ($jobs | any((.name | test($stop)) and .status == "completed") | not))' >/dev/null; then
        echo "Run $run still needs the $os_title GPU VMs."
        return 0
      fi
    done
  done
  return 1
}

# Sets active_vms to the VMs that are not deallocated: running, starting, stopping and stopped all bill compute.
find_active_vms() {
  local vm state
  active_vms=()
  for vm in "${vms[@]}"; do
    state=$(power_state "$vm")
    echo "$vm: $state"
    [[ $state == PowerState/deallocated || $state == PowerState/deallocating ]] || active_vms+=("$vm")
  done
}

# deallocate and reap: deallocate every VM that is not deallocated, unless another CI run still needs them. $1 is the
# annotation written before each deallocation (empty for none).
deallocate_all() {
  local annotation=$1 vm
  find_active_vms
  [[ ${#active_vms[@]} -gt 0 ]] || return 0
  if needed_by_other_run; then
    echo "Leaving ${active_vms[*]} running for that run; its own $GPU_VM_OS-stop, the reaper or the Azure backstop deallocates them."
    return 0
  fi
  for vm in "${active_vms[@]}"; do
    [[ -z $annotation ]] || echo "$annotation::$vm was running with no CI run needing it; deallocating."
    az vm deallocate --ids "$(vm_id "$vm")"
    echo "Deallocated $vm ($(power_state "$vm"))."
  done
}

case "${1:-}" in
  start) start ;;
  deallocate) deallocate_all '' ;;
  reap) deallocate_all "::warning title=$os_title GPU VM reaped" ;;
  *) echo "usage: $0 start|deallocate|reap" >&2; exit 2 ;;
esac
