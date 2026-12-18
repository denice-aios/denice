# Copyright (c) Denice.ai. All rights reserved.
# How busy the Windows GPU VM is, for its timing-sensitive fixtures. The first session after the VM sat deallocated for
# about 13 hours ran everything about twice as slowly (runs 50132251711 attempt 1 and 49857654931): most likely the
# Windows maintenance it missed while off (a Defender scan or signature update, Windows Update, .NET ngen, scheduled
# tasks) or a cold disk. Dot-source this file:
#   Save-DeniceHostState     the boot time, Defender's status and the running scheduled tasks, into the evidence
#   Wait-DeniceHostIdle      before the fixtures: waits, within a maximum, until the machine has been idle for a while,
#                            and logs every sample it waited on
#   Watch-DeniceHostLoad     during the fixtures (in its own process, Start-DeniceHostLoadSampler): one sample every few
#                            seconds into the evidence, until Stop-DeniceHostLoadSampler or its own maximum
# Every sample is one Get-DeniceHostLoad: the machine's CPU, disk and free memory and its busiest processes over one
# second, read from performance counters, which also see protected processes such as Defender's MsMpEng.

# The processes of the Windows maintenance a fixture must not share the machine with: Defender's engine and scans,
# servicing and Windows Update, .NET's native image generation, the compatibility appraiser and installers.
$script:DeniceMaintenanceProcesses = @(
    'MsMpEng', 'MpCmdRun', 'MpSigStub', 'NisSrv', 'TiWorker', 'TrustedInstaller', 'MoUsoCoreWorker', 'usocoreworker',
    'wuauclt', 'WaaSMedicAgent', 'mscorsvw', 'ngen', 'ngentask', 'CompatTelRunner', 'DismHost', 'msiexec', 'SearchIndexer'
)

# One sample over one second: total CPU, disk busy time and queue, free memory, and the busiest processes by CPU (in
# percent of the whole machine) with their I/O. Maintenance lists the maintenance processes using more than
# MaintenanceCpuPercent of the machine.
function Get-DeniceHostLoad {
    param([int]$Top = 5, [double]$MaintenanceCpuPercent = 3)
    $samples = (Get-Counter -ErrorAction SilentlyContinue -Counter @(
        '\Processor(_Total)\% Processor Time', '\PhysicalDisk(_Total)\% Idle Time', '\PhysicalDisk(_Total)\Current Disk Queue Length',
        '\Memory\Available MBytes', '\Process(*)\% Processor Time', '\Process(*)\IO Data Bytes/sec')).CounterSamples
    if (-not $samples) { throw 'The performance counters could not be read.' }
    $processors = [Environment]::ProcessorCount
    $value = { param($path) ($samples | Where-Object { $_.Path -like "*$path" } | Select-Object -First 1).CookedValue }
    $processes = @{}
    foreach ($sample in $samples | Where-Object { $_.Path -like '*\process(*' -and $_.InstanceName -notin @('_total', 'idle') }) {
        # Instances of one image are name, name#1, ...: they are added up under the image's name.
        $name = $sample.InstanceName -replace '#\d+$', ''
        if (-not $processes.ContainsKey($name)) { $processes[$name] = [pscustomobject]@{ name = $name; cpu = 0.0; ioMBps = 0.0 } }
        if ($sample.Path -like '*% processor time') { $processes[$name].cpu += $sample.CookedValue / $processors }
        else { $processes[$name].ioMBps += $sample.CookedValue / 1MB }
    }
    $busiest = @($processes.Values | Sort-Object cpu -Descending)
    [pscustomobject]@{
        time = Get-Date
        cpu = [double](& $value '\processor(_total)\% processor time')
        diskBusy = [Math]::Max(0, 100 - [double](& $value '\physicaldisk(_total)\% idle time'))
        diskQueue = [double](& $value '\physicaldisk(_total)\current disk queue length')
        availableMB = [double](& $value '\memory\available mbytes')
        top = @($busiest | Select-Object -First $Top)
        maintenance = @($busiest | Where-Object { $_.name -in $script:DeniceMaintenanceProcesses -and $_.cpu -gt $MaintenanceCpuPercent })
    }
}

# One sample as one line of the evidence.
function Format-DeniceHostLoad($Load) {
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $processes = ($Load.top | ForEach-Object { [string]::Format($inv, '{0} {1:F0}% {2:F1}MB/s', $_.name, $_.cpu, $_.ioMBps) }) -join ', '
    [string]::Format($inv, '{0:HH:mm:ss} cpu {1:F0}% disk {2:F0}% queue {3:F0} free {4:F0}MB | {5}',
        $Load.time, $Load.cpu, $Load.diskBusy, $Load.diskQueue, $Load.availableMB, $processes)
}

# One line into a log in the evidence and the step's output.
function Write-DeniceHostLog([string]$Path, [string]$Line) {
    Add-Content -Encoding UTF8 -LiteralPath $Path -Value $Line
    Write-Host $Line
}

# What keeps a sample from being idle, empty when it is idle.
function Get-DeniceHostBusyReasons($Load, [double]$CpuPercent, [double]$DiskPercent) {
    $inv = [Globalization.CultureInfo]::InvariantCulture
    @(
        if ($Load.cpu -ge $CpuPercent) { [string]::Format($inv, 'cpu {0:F0}% >= {1}%', $Load.cpu, $CpuPercent) }
        if ($Load.diskBusy -ge $DiskPercent) { [string]::Format($inv, 'disk {0:F0}% >= {1}%', $Load.diskBusy, $DiskPercent) }
        foreach ($process in $Load.maintenance) { [string]::Format($inv, '{0} {1:F0}%', $process.name, $process.cpu) }
    )
}

# The boot time, Defender's status and the scheduled tasks running now, into host-state.txt in the evidence.
function Save-DeniceHostState([string]$OutputDirectory, [string]$Label) {
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
    $defender = try {
        Get-MpComputerStatus | Format-List AMRunningMode, AMServiceEnabled, RealTimeProtectionEnabled, AntivirusSignatureLastUpdated,
            AntivirusSignatureAge, AntivirusSignatureVersion, QuickScanStartTime, QuickScanEndTime, QuickScanAge, FullScanStartTime,
            FullScanEndTime, FullScanAge | Out-String -Width 200
    } catch { "Defender's status could not be read: $($_.Exception.Message)" }
    $tasks = try {
        Get-ScheduledTask | Where-Object State -eq 'Running' | Format-Table -AutoSize TaskPath, TaskName | Out-String -Width 300
    } catch { "The scheduled tasks could not be read: $($_.Exception.Message)" }
    @(
        "== $Label at $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')"
        "Booted $($boot.ToString('yyyy-MM-dd HH:mm:ss zzz')), up $([int]((Get-Date) - $boot).TotalSeconds) s."
        '-- Defender', $defender.Trim(), '-- Scheduled tasks running', $tasks.Trim(), ''
    ) | Add-Content -Encoding UTF8 -LiteralPath (Join-Path $OutputDirectory 'host-state.txt')
}

# Waits until the machine has been idle for IdleSeconds in a row (every sample under CpuPercent CPU and DiskPercent disk
# busy, with no maintenance process busy), or until MaximumSeconds have passed: then it goes on with a warning, since the
# fixtures' own limits decide. Every sample and why it was not idle go to settle.txt in the evidence; the result goes to
# the step summary. Returns the seconds waited.
function Wait-DeniceHostIdle {
    param(
        [Parameter(Mandatory = $true)][string]$OutputDirectory,
        [int]$IdleSeconds = 20,
        [int]$MaximumSeconds = 600,
        [double]$CpuPercent = 15,
        [double]$DiskPercent = 25
    )
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    $log = Join-Path $OutputDirectory 'settle.txt'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $idleSince = $null
    $waitedOn = @{}
    Write-DeniceHostLog $log "Waiting until the machine is idle for $IdleSeconds s (cpu < $CpuPercent%, disk < $DiskPercent%, no busy maintenance process), at most $MaximumSeconds s."
    while ($true) {
        try {
            $load = Get-DeniceHostLoad
            $reasons = @(Get-DeniceHostBusyReasons $load $CpuPercent $DiskPercent)
            $line = (Format-DeniceHostLoad $load) + $(if ($reasons.Count) { ' | busy: ' + ($reasons -join ', ') } else { ' | idle' })
        } catch {
            # An unreadable sample is not idle.
            $reasons = @('counters unreadable')
            $line = "$(Get-Date -Format 'HH:mm:ss') $($_.Exception.Message)"
        }
        Write-DeniceHostLog $log $line
        foreach ($reason in $reasons) { $what = ($reason -split ' ')[0]; $waitedOn[$what] = 1 + $waitedOn[$what] }
        if ($reasons.Count) { $idleSince = $null } elseif ($null -eq $idleSince) { $idleSince = $clock.Elapsed.TotalSeconds }
        $waited = [int]$clock.Elapsed.TotalSeconds
        $on = ($waitedOn.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { "$($_.Key) ($($_.Value) samples)" }) -join ', '
        if ($null -ne $idleSince -and $clock.Elapsed.TotalSeconds - $idleSince -ge $IdleSeconds) {
            $result = "The machine settled after $waited s$(if ($on) { "; it waited on $on" } else { ': it was idle from the start' })."
            break
        }
        if ($clock.Elapsed.TotalSeconds -ge $MaximumSeconds) {
            $result = "The machine did not settle within $MaximumSeconds s (busy with $on); the fixtures run anyway."
            Write-Host "::warning title=Windows GPU VM still busy::$result"
            break
        }
    }
    Write-DeniceHostLog $log $result
    "settle: $result" | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
    return $waited
}

# Writes one sample every IntervalSeconds to Path until it is stopped or MaximumSeconds have passed.
function Watch-DeniceHostLoad([string]$Path, [int]$IntervalSeconds = 5, [int]$MaximumSeconds = 3600) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $MaximumSeconds) {
        $next = $clock.Elapsed.TotalSeconds + $IntervalSeconds
        $line = try { Format-DeniceHostLoad (Get-DeniceHostLoad) } catch { "$(Get-Date -Format 'HH:mm:ss') $($_.Exception.Message)" }
        Add-Content -Encoding UTF8 -LiteralPath $Path -Value $line
        $rest = $next - $clock.Elapsed.TotalSeconds
        if ($rest -gt 0) { Start-Sleep -Milliseconds ([int]($rest * 1000)) }
    }
}

# Starts Watch-DeniceHostLoad in its own process, writing to Path; returns the process for Stop-DeniceHostLoadSampler.
function Start-DeniceHostLoadSampler([string]$Path, [int]$IntervalSeconds = 5, [int]$MaximumSeconds = 3600) {
    $library = Join-Path $PSScriptRoot 'host-load.ps1'
    $command = ". '$library'; Watch-DeniceHostLoad -Path '$Path' -IntervalSeconds $IntervalSeconds -MaximumSeconds $MaximumSeconds"
    Start-Process -FilePath powershell.exe -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', ('"' + $command + '"')) -WindowStyle Hidden -PassThru
}

function Stop-DeniceHostLoadSampler($Process) {
    if ($Process -and -not $Process.HasExited) { & taskkill.exe /PID $Process.Id /T /F | Out-Null }
}
