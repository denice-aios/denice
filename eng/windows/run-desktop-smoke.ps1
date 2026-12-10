# Copyright (c) Denice.ai. All rights reserved.
# Starts Denice the way a user starts it: the loader denice.exe at the root of the install layout starts the versioned Rust
# entry (the host), which loads Denice Runtime into its own process with the loader handshake. Success here is
# application execution, not GPU certification.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PayloadDirectory,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [ValidateRange(1, 10)][double]$DurationSeconds = 2.5,
    [ValidateRange(10, 600)][int]$TimeoutSeconds = 120,
    [switch]$HardwareFixtures,
    [string]$HardwareFilter = 'Category=GpuHardware',
    [switch]$FilteredHardwareFixtures
)
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 loses ExitCode for a redirected Start-Process unless the handle is opened while it runs (run 45906718383).
if ($env:OS -ne 'Windows_NT') { throw 'Windows is required.' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ($HardwareFixtures) {
    . (Join-Path $PSScriptRoot 'read-sandbox-result.ps1')
    $payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
    $dotnet = Join-Path $payload 'dotnet/dotnet.exe'
    $tests = Join-Path $payload 'tests'
    $assembly = Join-Path $tests 'Denice.CrossPlatform.Tests.dll'
    if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf) -or -not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
        throw 'Hardware fixture payload must contain its pinned dotnet SDK and published win-x64 tests.'
    }
    if (Test-Path (Join-Path $output 'hardware.trx')) { throw 'Hardware fixture results already exist.' }
    Copy-Item -LiteralPath (Join-Path $payload 'fixture-source.txt'), (Join-Path $payload 'payload-sha256.json') -Destination $output
    # Start-Process joins ArgumentList on Windows PowerShell 5.1. Preserve one exact filter argument.
    $filterArgument = $HardwareFilter -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1'
    $process = Start-Process -FilePath $dotnet -WorkingDirectory $tests -ArgumentList @(
        'vstest', ('"' + $assembly + '"'), ('--TestCaseFilter:"' + $filterArgument + '"'),
        ('--TestAdapterPath:"' + $tests + '"'), ('--Settings:"' + (Join-Path $tests 'coverage.runsettings') + '"'),
        ('--ResultsDirectory:"' + $output + '"'),
        '--Logger:"trx;LogFileName=hardware.trx"'
    ) -RedirectStandardOutput (Join-Path $output 'hardware-fixtures.stdout.txt') `
      -RedirectStandardError (Join-Path $output 'hardware-fixtures.stderr.txt') -PassThru
    $null = $process.Handle
    try {
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) { throw "Hardware fixtures exceeded $TimeoutSeconds seconds." }
        if ($process.ExitCode -ne 0) { throw "Hardware fixtures exited $($process.ExitCode)." }
    } finally {
        if (-not $process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
        $process.Dispose()
        $media = Join-Path $tests 'hardware-fixture-output'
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
    # Coverage with the same .runsettings as every ordinary run; the TRX attachment copy under In\ is the same report.
    $reports = @(Get-ChildItem -LiteralPath $output -Recurse -File -Filter coverage.cobertura.xml | Where-Object { $_.FullName -notmatch '[\\/]In[\\/]' })
    if ($reports.Count -ne 1) { throw "win-x64 filter '$HardwareFilter' expected one hardware coverage report, found $($reports.Count)." }
    $coverage = New-Item -ItemType Directory -Force -Path (Join-Path $output 'hardware-coverage')
    Move-Item -LiteralPath $reports[0].FullName -Destination (Join-Path $coverage.FullName 'coverage.cobertura.xml')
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
$duration = $DurationSeconds.ToString([Globalization.CultureInfo]::InvariantCulture)
# Windows PowerShell 5.1's Start-Process has no -Environment: the child inherits this process's values, restored after.
$previous = @{ LOCALAPPDATA = $env:LOCALAPPDATA; APPDATA = $env:APPDATA }
$env:LOCALAPPDATA = $localAppData
$env:APPDATA = $appData
try {
    $process = Start-Process -FilePath $loader -WorkingDirectory $payload `
        -ArgumentList @('gui', '--run.duration', $duration, '--run.record', ('"' + $video + '"')) `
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
