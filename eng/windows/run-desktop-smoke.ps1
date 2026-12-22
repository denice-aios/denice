# Copyright (c) Denice.ai. All rights reserved.
# Starts Denice the way a user starts it: the loader denice.exe at the root of the install layout starts the versioned Rust
# entry (the host), which loads Denice Runtime into its own process with the loader handshake. Success here is
# application execution, not GPU certification.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PayloadDirectory,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [ValidateRange(1, 10)][double]$PauseSeconds = 2.5,
    # The desktop smoke's Diagnostics script, eng/desktop-smoke.yaml (the Sandbox passes its copy).
    [string]$SmokeScript = (Join-Path $PSScriptRoot '../desktop-smoke.yaml'),
    [ValidateRange(10, 600)][int]$TimeoutSeconds = 120,
    [switch]$HardwareFixtures,
    [string]$HardwareFilter = 'Category=GpuHardware',
    [switch]$FilteredHardwareFixtures,
    [switch]$HardwareCoverage
)
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 loses ExitCode for a redirected Start-Process unless the handle is opened while it runs (run 45906718383).
if ($env:OS -ne 'Windows_NT') { throw 'Windows is required.' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ($HardwareFixtures -or $HardwareCoverage) {
    . (Join-Path $PSScriptRoot 'read-sandbox-result.ps1')
    $payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
    $dotnet = Join-Path $payload 'dotnet/dotnet.exe'
    $tests = Join-Path $payload 'tests'
    $assembly = Join-Path $tests 'Denice.CrossPlatform.Tests.dll'
    if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf) -or -not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
        throw 'Hardware fixture payload must contain its pinned dotnet SDK and published win-x64 tests.'
    }
    $media = Join-Path $tests 'hardware-fixture-output'
    # One run of the payload's hardware fixtures through VSTest, under the time limit, its output kept in a results directory.
    # Its standard output and error go to <Log>.stdout.txt and <Log>.stderr.txt there; What names the run in its failure.
    # More holds further VSTest arguments, unquoted. A run that failed goes through eng/rerun-unstable-tests.py, which reruns
    # once, alone and the same way, each failed fixture whose failure's message carries the signature of one of its Unstable causes
    # (unstable-reruns.json and unstable-reruns\ in the results directory), and passes the run only when every failure was
    # such a fixture and passed its rerun.
    function Invoke-DeniceHardwareFixtures([string]$Filter, [string]$Results, [string]$Trx, [string[]]$More, [string]$Log, [string]$What) {
        # Start-Process joins ArgumentList on Windows PowerShell 5.1. Preserve one exact filter argument.
        $filterArgument = $Filter -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1'
        $process = Start-Process -FilePath $dotnet -WorkingDirectory $tests -ArgumentList (@(
            'vstest', ('"' + $assembly + '"'), ('--TestCaseFilter:"' + $filterArgument + '"'),
            ('--TestAdapterPath:"' + $tests + '"'), ('--ResultsDirectory:"' + $Results + '"')) + @($More | ForEach-Object { '"' + $_ + '"' }) + @(
            ('--Logger:"trx;LogFileName=' + $Trx + '"'))
        ) -RedirectStandardOutput (Join-Path $Results ($Log + '.stdout.txt')) `
          -RedirectStandardError (Join-Path $Results ($Log + '.stderr.txt')) -PassThru
        $null = $process.Handle
        try {
            if (-not $process.WaitForExit($TimeoutSeconds * 1000)) { throw "$What exceeded $TimeoutSeconds seconds." }
            $exitCode = $process.ExitCode
        } finally {
            if (-not $process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
            $process.Dispose()
        }
        if ($exitCode -eq 0) { return }
        # The Windows GPU job's pinned Python (DENICE_PYTHON), else one on PATH.
        $python = if ($env:DENICE_PYTHON) { $env:DENICE_PYTHON } else { 'python' }
        if (-not (Get-Command $python -CommandType Application -ErrorAction SilentlyContinue)) {
            throw "$What exited $exitCode, and this runner has no Python ($python) to rerun its Unstable failures (eng/rerun-unstable-tests.py)."
        }
        & $python -IB (Join-Path $PSScriptRoot '../rerun-unstable-tests.py') --label $What --exit-code $exitCode --results $Results `
            --trx-name $Trx --report (Join-Path $Results 'unstable-reruns.json') --dotnet $dotnet --cwd $tests --fixture-output $media `
            --timeout $TimeoutSeconds -- $dotnet vstest $assembly '--TestCaseFilter:{filter}' "--TestAdapterPath:$tests" '--ResultsDirectory:{results}' @More `
            '--Logger:trx;LogFileName=rerun.trx' | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "$What exited $exitCode." }
    }
}
# The hardware coverage pass, after the fixtures' timing pass (-HardwareFixtures) in the same output directory: the hardware
# fixtures again, with coverage, in the batches eng/gpu-coverage-batches.json names, each its own run under the time limit;
# then each batch's report into hardware-coverage\batch-<n>\. Real-time limits are not enforced with coverage (CoverageRun).
if ($HardwareCoverage) {
    if (-not (Test-Path -LiteralPath (Join-Path $output 'hardware.trx'))) { throw 'The coverage pass follows the fixtures timing pass.' }
    if ((Test-Path (Join-Path $output 'hardware-coverage')) -or (Test-Path (Join-Path $output 'coverage-batches'))) { throw 'Coverage output must be fresh.' }
    $batches = Get-DeniceCoverageBatches -Path (Join-Path $PSScriptRoot '../gpu-coverage-batches.json')
    for ($index = 0; $index -lt $batches.Count; $index++) {
        $batch = New-Item -ItemType Directory -Force -Path (Join-Path $output "coverage-batches/$($index + 1)")
        # The timing pass's fixture output is already kept in the evidence; each batch's fixtures create theirs afresh.
        if (Test-Path -LiteralPath $media) { Remove-Item -LiteralPath $media -Recurse -Force }
        Invoke-DeniceHardwareFixtures -Filter (Get-DeniceCoverageBatchFilter -Batch $batches[$index]) -Results $batch.FullName -Trx 'coverage.trx' `
            -More @('--Settings:' + (Join-Path $tests 'coverage.runsettings')) -Log 'coverage' -What "Coverage batch $($index + 1) of $($batches.Count)"
        Write-Host "Coverage batch $($index + 1) of $($batches.Count) passed."
    }
    Read-DeniceCoverageBatchResults -OutputDirectory $output -Batches $batches
    Write-Host "win-x64 hardware coverage: $($batches.Count) batches, every fixture passed with coverage."
    return
}
if ($HardwareFixtures) {
    if (Test-Path (Join-Path $output 'hardware.trx')) { throw 'Hardware fixture results already exist.' }
    Copy-Item -LiteralPath (Join-Path $payload 'fixture-source.txt'), (Join-Path $payload 'payload-sha256.json') -Destination $output
    # The timing pass, without coverage collection: these fixtures measure real time (frame pacing, sound and picture in
    # sync, the orb's cost), and coverage slows the code many times over (Tim, 2026-12-10). The hardware coverage comes from
    # the coverage pass that follows (-HardwareCoverage).
    # How busy the machine was while they ran: one sample every five seconds into host-load.txt (eng/windows/host-load.ps1).
    . (Join-Path $PSScriptRoot 'host-load.ps1')
    $sampler = Start-DeniceHostLoadSampler -Path (Join-Path $output 'host-load.txt') -MaximumSeconds ($TimeoutSeconds + 60)
    try {
        Invoke-DeniceHardwareFixtures -Filter $HardwareFilter -Results $output -Trx 'hardware.trx' -More @() -Log 'hardware-fixtures' -What 'Hardware fixtures'
    } finally {
        Stop-DeniceHostLoadSampler $sampler
        if (Test-Path -LiteralPath $media -PathType Container) {
            Copy-Item -LiteralPath $media -Destination (Join-Path $output 'hardware-fixtures') -Recurse
        }
    }
    if ($FilteredHardwareFixtures -and (Test-DeniceEmptyHardwareSelection -OutputDirectory $output)) {
        $message = "The requested test filters select no GpuHardware test on win-x64 ($HardwareFilter)."
        Set-Content -LiteralPath (Join-Path $output 'hardware-selection-empty.txt') -Value $message -Encoding UTF8
        Write-Host $message
        return
    }
    Read-DeniceHardwareFixtureResult -OutputDirectory $output -Filtered:$FilteredHardwareFixtures | Out-Null
    if ($FilteredHardwareFixtures) {
        Write-Host "Selected Windows hardware fixtures passed ($HardwareFilter)."
        return
    }
    Write-Host 'Isolated win-x64 graphics and hardware-encoder fixtures passed, including decoded video checks. CEF callback safety, product audio, and ARM64 execution remain untested.'
    return
}
$video = Join-Path $output 'denice-orb.mp4'
if (Test-Path $video) { throw 'The recording destination already exists.' }
$payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
$loader = Join-Path $payload 'denice.exe'
if (-not (Test-Path -LiteralPath $loader -PathType Leaf)) { throw 'Expected the loader denice.exe at the root of the win-x64 install layout.' }
$entries = @(Get-ChildItem -LiteralPath (Join-Path $payload 'versions') -Directory | ForEach-Object {
    Get-ChildItem -LiteralPath $_.FullName -Filter 'denice-v*-win-x64.exe' -File
})
if ($entries.Count -ne 1) { throw 'Expected exactly one win-x64 versioned entry in the install layout.' }
$entry = $entries[0]
if (-not (Test-Path (Join-Path $entry.DirectoryName 'Denice.Runtime.dll'))) { throw 'The packaged Runtime is missing beside the Rust entry.' }
$started = Join-Path $entry.DirectoryName '.started'
if (Test-Path -LiteralPath $started) { throw 'The install layout must be fresh: its version already records a start.' }
# Denice runs with temporary per-user data folders, with its background update check switched off through its own
# Settings, so the run never reaches the network or the runner's own settings (as eng/loader-e2e-test.sh does).
$userData = Join-Path ([IO.Path]::GetTempPath()) ('denice-smoke-' + [Guid]::NewGuid().ToString('N'))
$localAppData = Join-Path $userData 'LocalAppData'
$appData = Join-Path $userData 'AppData'
New-Item -ItemType Directory -Force -Path (Join-Path $localAppData 'Denice'), $appData | Out-Null
[IO.File]::WriteAllText((Join-Path $localAppData 'Denice\settings.yaml'), "updates.enabled: false`n")
# The run's Diagnostics script, eng/desktop-smoke.yaml (the one the Linux smoke and the Rosetta probe run) with its pause
# set to the selected interval: from the boot thump it pauses, then asks for Denice's normal shutdown, which finishes the
# recording. The external timeout stays: a script cannot stop a Denice that hangs.
$pause = $PauseSeconds.ToString([Globalization.CultureInfo]::InvariantCulture)
$smoke = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $SmokeScript).Path)
if (-not $smoke.Contains('seconds: 2.5')) { throw "The smoke script $SmokeScript no longer pauses 2.5 seconds, the pause this run sets." }
$script = Join-Path $userData 'smoke.yaml'
[IO.File]::WriteAllText($script, $smoke.Replace('seconds: 2.5', "seconds: $pause"))
# Windows PowerShell 5.1's Start-Process has no -Environment: the child inherits this process's values, restored after.
$previous = @{ LOCALAPPDATA = $env:LOCALAPPDATA; APPDATA = $env:APPDATA }
$env:LOCALAPPDATA = $localAppData
$env:APPDATA = $appData
try {
    $process = Start-Process -FilePath $loader -WorkingDirectory $payload `
        -ArgumentList @('gui', '--run.diagnosticsScript', ('"' + $script + '"'), '--run.record', ('"' + $video + '"')) `
        -RedirectStandardOutput (Join-Path $output 'application.stdout.txt') `
        -RedirectStandardError (Join-Path $output 'application.stderr.txt') -PassThru
} finally {
    $env:LOCALAPPDATA = $previous.LOCALAPPDATA
    $env:APPDATA = $previous.APPDATA
}
$null = $process.Handle
try {
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        throw "DENICE exceeded $TimeoutSeconds seconds; partial evidence is preserved."
    }
    if ($process.ExitCode -ne 0) { throw "DENICE exited $($process.ExitCode)." }
    if (-not (Test-Path $video) -or (Get-Item $video).Length -eq 0) { throw 'DENICE did not produce a nonempty MP4.' }
    # Denice Runtime writes .started only when the loader handshake reached it, so its presence proves the loader path.
    if (-not (Test-Path -LiteralPath $started -PathType Leaf)) { throw 'Denice Runtime did not record a start through the loader (no .started marker).' }
    "The loader $loader started $($entry.Name), and Denice Runtime recorded the loader handshake in $(Split-Path -Leaf $entry.DirectoryName)\.started." |
        Tee-Object -FilePath (Join-Path $output 'loader-launch.txt')
    Write-Host 'DENICE exited zero and produced an MP4. Playback, GPU use, texture import, frame rate, and audio synchronization still require validation.'
} finally {
    if (-not $process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
    $process.Dispose()
}
Remove-Item -LiteralPath $userData -Recurse -Force
