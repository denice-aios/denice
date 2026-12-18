# Copyright (c) Denice.ai. All rights reserved.
# Shared validation for the controller and its platform-independent fixture tests.
function Read-DeniceSandboxResult {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$OutputDirectory,
        [Parameter(Mandatory = $true)][Guid]$JobId,
        [switch]$HardwareFixtures
    )
    $result = Get-Content -LiteralPath (Join-Path $OutputDirectory 'result.json') -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    if ($null -eq $result -or $result -is [Array]) { throw 'Guest completion must be one object.' }
    if ($result.jobId -cne $JobId.ToString()) { throw 'Guest completion belongs to a different job.' }
    if ($result.exitCode -isnot [int] -and $result.exitCode -isnot [long]) { throw 'Guest completion has no integer exit code.' }
    if ($result.exitCode -ne 0) { throw "Guest test failed: $($result.message)" }
    $expectedKind = if ($HardwareFixtures) { 'hardware-fixtures' } else { 'application' }
    if ($result.checkKind -cne $expectedKind) { throw 'Guest completed a different check than the controller requested.' }
    if ($HardwareFixtures) {
        Read-DeniceHardwareFixtureResult -OutputDirectory $OutputDirectory | Out-Null
        return $result
    }
    $video = Get-Item -LiteralPath (Join-Path $OutputDirectory 'denice-orb.mp4') -ErrorAction Stop
    if ($video.PSIsContainer -or $video.Length -le 0 -or ($video.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Guest reported success without a nonempty regular video file.'
    }
    return $result
}


# Both direct execution and Sandbox completion use the same required-fixture checks.
# The failed tests eng/rerun-unstable-tests.py reran alone and that passed, when every failure of the run beside this
# directory's report was a known unstable cause and passed its rerun (unstable-reruns.json); none otherwise.
function Get-DeniceRerunPassed {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Directory)
    $path = Join-Path $Directory 'unstable-reruns.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return @() }
    $report = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($report.exit_code -eq 0 -or -not $report.passed) { return @() }
    return @($report.failures | Where-Object { $_.rerun -and $_.rerun.outcome -eq 'Passed' } | ForEach-Object { $_.test })
}

# Whether a run's results passed: every result passed, or failed and passed its rerun (Get-DeniceRerunPassed), and the
# counters agree; the run completed, or failed only by those reruns' first failures.
function Test-DeniceRunPassed {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][xml]$Report, [string[]]$RerunPassed = @())
    $results = @($Report.TestRun.Results.UnitTestResult)
    $counters = $Report.TestRun.ResultSummary.Counters
    $failed = @($results | Where-Object { $_.outcome -ne 'Passed' })
    $outcomes = @('Completed') + @(if (@($RerunPassed).Count -gt 0) { 'Failed' })
    return ($outcomes -contains $Report.TestRun.ResultSummary.outcome -and $results.Count -ge 1 -and
        [int]$counters.executed -eq $results.Count -and [int]$counters.passed -eq ($results.Count - $failed.Count) -and
        @($failed | Where-Object { $_.outcome -ne 'Failed' -or $RerunPassed -notcontains $_.testName }).Count -eq 0)
}

function Read-DeniceHardwareFixtureResult {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$OutputDirectory, [switch]$Filtered)
    $required = @('hardware.trx')
    if (-not $Filtered) { $required += 'hardware-fixtures/hardware.mp4' }
    foreach ($relative in $required) {
        $file = Get-Item -LiteralPath (Join-Path $OutputDirectory $relative) -ErrorAction Stop
        if ($file.PSIsContainer -or $file.Length -le 0 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Missing nonempty regular fixture artifact: $relative"
        }
    }
    [xml]$report = Get-Content -LiteralPath (Join-Path $OutputDirectory 'hardware.trx') -Raw
    $results = @($report.TestRun.Results.UnitTestResult)
    if ([int]$report.TestRun.ResultSummary.Counters.total -ne $results.Count -or
        -not (Test-DeniceRunPassed -Report $report -RerunPassed @(Get-DeniceRerunPassed -Directory $OutputDirectory))) {
        throw 'Hardware fixture report is incomplete, skipped, or failed.'
    }
    if ($Filtered) {
        if (@($results | Where-Object { -not (Test-DeniceHardwareFixtureClass -Name $_.testName) }).Count -ne 0) {
            throw 'The filtered hardware results contain a different fixture class.'
        }
    } else {
        Assert-DeniceHardwareFixtureNames -Names @($results | ForEach-Object { $_.testName })
    }
    # The hardware coverage, when present: one report for each batch of the coverage pass (eng/gpu-coverage-batches.json).
    $coverage = Join-Path $OutputDirectory 'hardware-coverage'
    if (Test-Path -LiteralPath $coverage) {
        $folder = Get-Item -LiteralPath $coverage -Force
        if (-not $folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Hardware coverage must be a regular directory.' }
        $reports = @(Get-ChildItem -LiteralPath $coverage -Recurse -Force -Filter coverage.cobertura.xml)
        if ($reports.Count -eq 0) { throw 'Hardware coverage holds no report.' }
        foreach ($item in $reports) {
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Hardware coverage must be regular files.' }
            [xml]$cobertura = Get-Content -LiteralPath $item.FullName -Raw
            $packages = @($cobertura.coverage.packages.package | Where-Object { $_.name -eq 'Denice.CrossPlatform.Windows' })
            if (-not $Filtered -and ($packages.Count -ne 1 -or @($packages[0].SelectNodes('.//line')).Count -eq 0)) { throw 'Hardware coverage does not instrument Denice.CrossPlatform.Windows.' }
        }
    }
    return $report
}


# The coverage pass's batches (eng/gpu-coverage-batches.json): every Windows hardware fixture in exactly one batch, and
# nothing else; the orb cost measures are left out. Each batch is its fixtures' full names.
function Get-DeniceCoverageBatches {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)
    $data = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    $batches = @(foreach ($batch in $data.'win-x64') { , @($batch | ForEach-Object { $data.class + '.' + $_ }) })
    $named = @($batches | ForEach-Object { $_ })
    $fixtures = @(@($script:DeniceGpuFixtureCases + 'ImportedTexturePreservesColorAndOrientation') | ForEach-Object { $data.class + '.' + $_ })
    if (@($batches | Where-Object { $_.Count -eq 0 }).Count -ne 0 -or @($named | Select-Object -Unique).Count -ne $named.Count) {
        throw 'A coverage batch is empty, or a fixture is in more than one batch.'
    }
    if (@(Compare-Object -ReferenceObject $fixtures -DifferenceObject $named).Count -ne 0) {
        throw 'The coverage batches must hold exactly the Windows hardware fixtures.'
    }
    return , $batches
}

# One VSTest filter for a coverage batch.
function Get-DeniceCoverageBatchFilter {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string[]]$Batch)
    return (@($Batch | ForEach-Object { 'FullyQualifiedName=' + $_ }) -join '|')
}

# Each batch ran exactly its fixtures (a theory's cases by its method), every one passed, and wrote one coverage report
# (vstest's attachment copy under In\ is the same report), moved to hardware-coverage\batch-<n>\.
function Read-DeniceCoverageBatchResults {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$OutputDirectory, [Parameter(Mandatory = $true)][object[]]$Batches)
    for ($index = 0; $index -lt $Batches.Count; $index++) {
        $number = $index + 1
        $run = Join-Path $OutputDirectory "coverage-batches/$number"
        [xml]$report = Get-Content -LiteralPath (Join-Path $run 'coverage.trx') -Raw
        $results = @($report.TestRun.Results.UnitTestResult)
        if (-not (Test-DeniceRunPassed -Report $report -RerunPassed @(Get-DeniceRerunPassed -Directory $run))) {
            throw "Coverage batch $number is incomplete, skipped, or failed."
        }
        $ran = @($results | ForEach-Object { $_.testName.Split('(')[0].Trim() } | Select-Object -Unique)
        if (@(Compare-Object -ReferenceObject @($Batches[$index]) -DifferenceObject $ran).Count -ne 0) { throw "Coverage batch $number did not run exactly its fixtures." }
        # The batch's own report: not vstest's attachment copy under In/, nor a rerun's (unstable-reruns/).
        $reports = @(Get-ChildItem -LiteralPath $run -Recurse -File -Filter coverage.cobertura.xml | Where-Object { $_.FullName -notmatch '[\\/](In|unstable-reruns)[\\/]' })
        if ($reports.Count -ne 1) { throw "Coverage batch $number expected one coverage report, found $($reports.Count)." }
        $target = New-Item -ItemType Directory -Force -Path (Join-Path $OutputDirectory "hardware-coverage/batch-$number")
        Move-Item -LiteralPath $reports[0].FullName -Destination (Join-Path $target.FullName 'coverage.cobertura.xml')
    }
}


# True only when VSTest completed and reported that the requested filter matches no test on this machine. A probe's
# filter chosen for other systems can select no GpuHardware test here; that is not a fixture failure.
function Test-DeniceEmptyHardwareSelection {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$OutputDirectory)
    [xml]$report = Get-Content -LiteralPath (Join-Path $OutputDirectory 'hardware.trx') -Raw -ErrorAction Stop
    $summary = $report.TestRun.ResultSummary
    $counters = $summary.Counters
    $results = @($report.TestRun.Results.UnitTestResult | Where-Object { $null -ne $_ })
    $notices = @($summary.RunInfos.RunInfo | Where-Object { $null -ne $_ -and "$($_.Text)".StartsWith('No test matches the given testcase filter') })
    return ($summary.outcome -eq 'Completed' -and $null -ne $counters -and [int]$counters.total -eq 0 -and
        [int]$counters.executed -eq 0 -and $results.Count -eq 0 -and $notices.Count -gt 0)
}


# Verifies the intentionally constructed SDK/test payload before any code is executed.
function Assert-DeniceFixturePayload {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$PayloadDirectory,
        [Parameter(Mandatory = $true)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$ExpectedCommit
    )
    $root = (Get-Item -LiteralPath $PayloadDirectory -Force -ErrorAction Stop)
    if (-not $root.PSIsContainer -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Fixture payload root must be a regular directory.' }
    $rootPath = $root.FullName.TrimEnd([IO.Path]::DirectorySeparatorChar)
    $prefix = $rootPath + [IO.Path]::DirectorySeparatorChar
    $files = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
    $pending = New-Object 'Collections.Generic.Queue[string]'
    $pending.Enqueue($rootPath)
    while ($pending.Count -gt 0) {
        foreach ($child in Get-ChildItem -LiteralPath $pending.Dequeue() -Force) {
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Fixture payload contains a reparse path: $($child.Name)" }
            if ($child.PSIsContainer) { $pending.Enqueue($child.FullName) } else {
                $relative = $child.FullName.Substring($prefix.Length).Replace('\', '/')
                if ($files.ContainsKey($relative)) { throw 'Fixture payload has duplicate case-insensitive file paths.' }
                $files.Add($relative, $child.FullName)
            }
        }
    }
    $manifestPath = Join-Path $rootPath 'payload-sha256.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest -isnot [Array] -or $manifest.Count -eq 0) { throw 'Fixture manifest must be a nonempty array.' }
    $listed = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $manifest) {
        if ($item.path -isnot [string] -or [string]::IsNullOrWhiteSpace($item.path) -or
            $item.sha256 -isnot [string] -or $item.sha256 -notmatch '^[a-fA-F0-9]{64}$') { throw 'Fixture manifest entry must contain a relative path and SHA256.' }
        $relative = $item.path.Replace('\', '/')
        if ($relative -eq 'payload-sha256.json' -or $relative.StartsWith('/') -or $relative.Contains(':') -or
            @($relative.Split('/') | Where-Object { $_ -eq '' -or $_ -eq '.' -or $_ -eq '..' }).Count -ne 0 -or
            -not $listed.Add($relative)) { throw 'Fixture manifest has an invalid or duplicate path.' }
        if (-not $files.ContainsKey($relative)) { throw "Fixture manifest file is absent: $relative" }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $files[$relative]).Hash -ine $item.sha256) { throw "Fixture SHA256 mismatch: $relative" }
    }
    if ($files.Count -ne ($listed.Count + 1)) { throw 'Fixture manifest does not cover the exact payload file set.' }
    $source = @(Get-Content -LiteralPath (Join-Path $rootPath 'fixture-source.txt') | Where-Object { $_ -match '^fixture_commit=' })
    if ($source.Count -ne 1 -or $source[0] -ine ('fixture_commit=' + $ExpectedCommit)) { throw 'Fixture source commit does not match the requested build.' }
    $sdkVersion = (Get-Content -LiteralPath (Join-Path $rootPath 'global.json') -Raw | ConvertFrom-Json).sdk.version
    if ($sdkVersion -isnot [string] -or $sdkVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Fixture SDK pin is invalid.' }
    foreach ($required in @('fixture-source.txt', 'global.json', 'dotnet/dotnet.exe', "dotnet/sdk/$sdkVersion/vstest.console.dll",
        'tests/Denice.CrossPlatform.Tests.dll', 'tests/Denice.CrossPlatform.Tests.runtimeconfig.json',
        'tests/testhost.dll', 'tests/xunit.runner.visualstudio.testadapter.dll',
        'tests/av_libglesv2.dll', 'tests/libSkiaSharp.dll', 'tests/hostfxr.dll', 'tests/hostpolicy.dll', 'tests/coreclr.dll',
        'tests/coverage.runsettings', 'tests/coverlet.collector.dll', 'tests/coverlet.core.dll', "dotnet/sdk/$sdkVersion/datacollector.dll")) {
        if (-not $listed.Contains($required)) { throw "Fixture payload is missing a required runtime/test file: $required" }
    }
}


# One required-case definition serves discovery, completed-result validation and the coverage batches: the Windows hardware
# fixtures (besides the texture import's two cases, checked by format) and the orb cost measures.
$script:DeniceGpuFixtureCases = @('HardwareWindowSubmitsDistinctGpuFramesAndCloses', 'HardwareEncoderDecodesFramesWithCorrectOrientationAndTimes', 'HardwareEncoderKeepsUnevenFrameTimes', 'TheScreenStartsInNoneAndDiagnosticsOpensAndClosesTheEmptyDisplayInGoldenRight', 'TheCoreOpensDiagnosticsAndShowsTheOsAndCpuCardsWithTheRunner', 'ImportDevicePicturesOpenOnTheDrawDeviceAndTheSharedFenceReachesEveryFrame', 'SecondBrowserInstanceRunsInItsOwnRequestContext')
$script:DeniceOrbCostCases = @('TheOrbsCostIsMeasuredPartByPart', 'ADegradedFrame_CostsLittleMoreThanAnIdleOne')
# The classes whose Category=GpuHardware tests run on win-x64: the fixtures, and the orb's cost measured on the real clock.
function Test-DeniceHardwareFixtureClass {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Name)
    return $Name -like 'Denice.CrossPlatform.Tests.DesktopGpuTests.*' -or $Name -like 'Denice.CrossPlatform.Tests.OrbCostTests.*'
}

function Assert-DeniceHardwareFixtureNames {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Names)
    if ($Names.Count -ne 11) { throw 'Expected exactly the nine Windows GPU cases and the two orb cost measures.' }
    foreach ($name in @($script:DeniceGpuFixtureCases + $script:DeniceOrbCostCases)) {
        if (@($Names | Where-Object { $_ -match ('(^|\.)' + $name + '$') }).Count -ne 1) {
            throw "Required hardware fixture is absent or duplicated: $name"
        }
    }
    $imports = @($Names | Where-Object { $_ -match '(^|\.)ImportedTexturePreservesColorAndOrientation\(' })
    # Each case names its GpuFormat member: ImportedTexturePreservesColorAndOrientation(textureFormat: "Rgba8", ...).
    foreach ($format in @('Rgba8', 'Bgra8')) {
        if (@($imports | Where-Object { $_.Contains('(textureFormat: "' + $format + '",') }).Count -ne 1) {
            throw "Required texture import fixture is absent or duplicated: $format"
        }
    }
}

function Assert-DeniceHardwareFixtureDiscovery {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$ReportPath)
    $lines = @(Get-Content -LiteralPath $ReportPath)
    if (@($lines | Where-Object { $_ -match '(?i)(Test Run Aborted|TestPlatformException|fatal error|No test matches|^\s*Error\b|exited with error)' }).Count -ne 0) {
        throw 'Published fixture discovery reported an error, regardless of its process exit code.'
    }
    $names = @($lines | Where-Object { $_ -match '^\s+' -and (Test-DeniceHardwareFixtureClass -Name $_.Trim()) } | ForEach-Object { $_.Trim() })
    Assert-DeniceHardwareFixtureNames -Names $names
}
