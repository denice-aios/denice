# Copyright (c) Denice.ai. All rights reserved.
# Runs with PowerShell on any host. Does not launch Windows Sandbox.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'read-sandbox-result.ps1')
$directory = Join-Path ([IO.Path]::GetTempPath()) ('denice-result-' + [Guid]::NewGuid())
$jobId = [Guid]::NewGuid()
$passed = 0
function Assert-Rejected([string]$Name, [scriptblock]$Action) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    if (-not $rejected) { throw "Incorrectly accepted: $Name" }
    $script:passed++
}
function Write-Result($Value) {
    if (-not $Value.ContainsKey('checkKind')) { $Value.checkKind = 'application' }
    $Value | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'result.json')
}
try {
    New-Item -ItemType Directory $directory | Out-Null
    $read = { Read-DeniceSandboxResult -OutputDirectory $directory -JobId $jobId }
    Assert-Rejected 'missing completion' $read
    'invalid JSON' | Set-Content (Join-Path $directory 'result.json')
    Assert-Rejected 'malformed completion' $read
    Write-Result @{ jobId = [Guid]::NewGuid().ToString(); exitCode = 0 }
    Assert-Rejected 'different job' $read
    Write-Result @{ jobId = $jobId.ToString(); exitCode = '0' }
    Assert-Rejected 'string exit code' $read
    Write-Result @{ jobId = $jobId.ToString() }
    Assert-Rejected 'missing exit code' $read
    Write-Result @{ jobId = $jobId.ToString(); exitCode = 1; message = 'application failed' }
    Assert-Rejected 'failed application' $read
    Write-Result @{ jobId = $jobId.ToString(); exitCode = 0 }
    Assert-Rejected 'missing footage' $read
    $video = Join-Path $directory 'denice-orb.mp4'
    [IO.File]::WriteAllBytes($video, [byte[]]@())
    Assert-Rejected 'empty footage' $read
    Remove-Item $video
    New-Item -ItemType Directory $video | Out-Null
    Assert-Rejected 'directory posing as footage' $read
    Remove-Item $video
    [IO.File]::WriteAllBytes($video, [byte[]]@(1, 2, 3))
    $result = & $read
    if ($result.exitCode -ne 0) { throw 'Valid execution result was not accepted.' }
    $passed++
    Write-Result @{ jobId = $jobId.ToString(); exitCode = 0; checkKind = 'hardware-fixtures' }
    Assert-Rejected 'different requested check' $read
    $readHardware = { Read-DeniceSandboxResult -OutputDirectory $directory -JobId $jobId -HardwareFixtures }
    Assert-Rejected 'hardware report missing' $readHardware
    $media = Join-Path $directory 'hardware-fixtures'
    New-Item -ItemType Directory $media | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $media 'hardware.mp4'), [byte[]]@(1, 2, 3))
    $trx = @'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
<Results>
<UnitTestResult testName="HardwareWindowSubmitsDistinctGpuFramesAndCloses" outcome="Passed" />
<UnitTestResult testName="HardwareEncoderDecodesFramesWithCorrectOrientationAndTimes" outcome="Passed" />
<UnitTestResult testName="HardwareEncoderKeepsUnevenFrameTimes" outcome="Passed" />
<UnitTestResult testName="ImportedTexturePreservesColorAndOrientation(textureFormat: &quot;Rgba8&quot;, colorType: Rgba8888)" outcome="Passed" />
<UnitTestResult testName="ImportedTexturePreservesColorAndOrientation(textureFormat: &quot;Bgra8&quot;, colorType: Bgra8888)" outcome="Passed" />
<UnitTestResult testName="TheScreenStartsInNoneAndDiagnosticsOpensAndClosesTheEmptyDisplayInGoldenRight" outcome="Passed" />
<UnitTestResult testName="TheCoreOpensDiagnosticsAndShowsTheOsAndCpuCardsWithTheRunner" outcome="Passed" />
<UnitTestResult testName="ImportDevicePicturesOpenOnTheDrawDeviceAndTheSharedFenceReachesEveryFrame" outcome="Passed" />
<UnitTestResult testName="SecondBrowserInstanceRunsInItsOwnRequestContext" outcome="Passed" />
<UnitTestResult testName="TheOrbsCostIsMeasuredPartByPart" outcome="Passed" />
<UnitTestResult testName="ADegradedFrame_CostsLittleMoreThanAnIdleOne" outcome="Passed" />
</Results>
<ResultSummary outcome="Completed"><Counters total="11" executed="11" passed="11" /></ResultSummary>
</TestRun>
'@
    $trxPath = Join-Path $directory 'hardware.trx'
    $trx.Replace('outcome="Passed"', 'outcome="NotExecuted"') | Set-Content $trxPath
    Assert-Rejected 'skipped hardware fixtures' $readHardware
    $trx.Replace('HardwareEncoderDecodesFramesWithCorrectOrientationAndTimes', 'SomeOtherTest') | Set-Content $trxPath
    Assert-Rejected 'encoder fixture absent' $readHardware
    $trx.Replace('ADegradedFrame_CostsLittleMoreThanAnIdleOne', 'SomeOtherTest') | Set-Content $trxPath
    Assert-Rejected 'orb cost measure absent' $readHardware
    $trx.Replace('&quot;Bgra8&quot;', '&quot;Rgba8&quot;') | Set-Content $trxPath
    Assert-Rejected 'BGRA fixture absent and RGBA duplicated' $readHardware
    $trx.Replace('executed="11"', 'executed="10"') | Set-Content $trxPath
    Assert-Rejected 'incomplete execution counters' $readHardware
    # A failed fixture is accepted only when its rerun passed and every failure of the run was rerun and passed
    # (eng/rerun-unstable-tests.py's unstable-reruns.json).
    $failedTrx = $trx.Replace('<UnitTestResult testName="SecondBrowserInstanceRunsInItsOwnRequestContext" outcome="Passed" />', '<UnitTestResult testName="SecondBrowserInstanceRunsInItsOwnRequestContext" outcome="Failed" />').Replace('<ResultSummary outcome="Completed"><Counters total="11" executed="11" passed="11" />', '<ResultSummary outcome="Failed"><Counters total="11" executed="11" passed="10" />')
    $failedTrx | Set-Content $trxPath
    Assert-Rejected 'failed fixture without a rerun' $readHardware
    $reruns = Join-Path $directory 'unstable-reruns.json'
    '{"exit_code": 1, "passed": false, "failures": [{"test": "SecondBrowserInstanceRunsInItsOwnRequestContext", "rerun": {"outcome": "Passed"}}]}' | Set-Content $reruns
    Assert-Rejected 'failed fixture whose run did not pass its reruns' $readHardware
    '{"exit_code": 1, "passed": true, "failures": [{"test": "TheOrbsCostIsMeasuredPartByPart", "rerun": {"outcome": "Passed"}}]}' | Set-Content $reruns
    Assert-Rejected 'failed fixture that was not the one rerun' $readHardware
    '{"exit_code": 1, "passed": true, "failures": [{"test": "SecondBrowserInstanceRunsInItsOwnRequestContext", "rerun": {"outcome": "Passed"}}]}' | Set-Content $reruns
    $null = & $readHardware
    $passed++
    Remove-Item -LiteralPath $reruns
    $trx | Set-Content $trxPath
    $hardwareResult = & $readHardware
    if ($hardwareResult.checkKind -ne 'hardware-fixtures') { throw 'Hardware result was not accepted.' }
    $passed++
    # The coverage pass's reports, one for each batch: each must instrument the Windows implementation.
    $coverage = New-Item -ItemType Directory -Force -Path (Join-Path $directory 'hardware-coverage')
    Assert-Rejected 'hardware coverage with no report' $readHardware
    $batch = New-Item -ItemType Directory -Force -Path (Join-Path $coverage.FullName 'batch-1')
    $report = Join-Path $batch.FullName 'coverage.cobertura.xml'
    '<coverage><packages><package name="Denice.CrossPlatform.Windows"><classes><class filename="a.cs"><lines><line number="1" hits="1" /></lines></class></classes></package></packages></coverage>' | Set-Content $report
    $null = & $readHardware
    $passed++
    '<coverage><packages><package name="Denice.Engine" /></packages></coverage>' | Set-Content $report
    Assert-Rejected 'hardware coverage without the Windows implementation' $readHardware
    Remove-Item -LiteralPath $coverage.FullName -Recurse -Force
    $batches = Get-DeniceCoverageBatches -Path (Join-Path $PSScriptRoot '../gpu-coverage-batches.json')
    if ($batches.Count -lt 2) { throw 'The coverage pass has no batches.' }
    $passed++
    if (Test-DeniceEmptyHardwareSelection -OutputDirectory $directory) { throw 'A run with passing fixtures was read as an empty selection.' }
    $passed++
    # VSTest's report when a probe's filter matches no GpuHardware test on this machine (run 48199233412).
    $emptyTrx = @'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
<ResultSummary outcome="Completed">
<Counters total="0" executed="0" passed="0" failed="0" />
<RunInfos><RunInfo outcome="Warning"><Text>No test matches the given testcase filter `(Category=GpuHardware)&amp;(FullyQualifiedName~Elsewhere)` in Denice.CrossPlatform.Tests.dll</Text></RunInfo></RunInfos>
</ResultSummary>
</TestRun>
'@
    $emptyTrx | Set-Content $trxPath
    if (-not (Test-DeniceEmptyHardwareSelection -OutputDirectory $directory)) { throw 'An empty filtered selection was not recognised.' }
    $passed++
    Assert-Rejected 'empty selection read as passing fixtures' { Read-DeniceHardwareFixtureResult -OutputDirectory $directory -Filtered }
    $emptyTrx.Replace('No test matches', 'Test Run Aborted:') | Set-Content $trxPath
    if (Test-DeniceEmptyHardwareSelection -OutputDirectory $directory) { throw 'An aborted run with no results was read as an empty selection.' }
    $passed++
    $emptyTrx.Replace('outcome="Completed"', 'outcome="Failed"') | Set-Content $trxPath
    if (Test-DeniceEmptyHardwareSelection -OutputDirectory $directory) { throw 'A failed run was read as an empty selection.' }
    $passed++
    $trx | Set-Content $trxPath
    [xml]$validTrx = $trx
    $discoveryPath = Join-Path $directory 'discovery.txt'
    $discovery = @($validTrx.TestRun.Results.UnitTestResult | ForEach-Object { '    Denice.CrossPlatform.Tests.DesktopGpuTests.' + $_.testName })
    $discovery | Set-Content $discoveryPath
    Assert-DeniceHardwareFixtureDiscovery -ReportPath $discoveryPath
    $passed++
    @($discovery + 'Test Run Aborted') | Set-Content $discoveryPath
    Assert-Rejected 'discovery aborted despite listing cases' { Assert-DeniceHardwareFixtureDiscovery -ReportPath $discoveryPath }
    @($discovery[0], $discovery[1], $discovery[2], $discovery[2]) | Set-Content $discoveryPath
    Assert-Rejected 'discovery duplicates RGBA and omits BGRA' { Assert-DeniceHardwareFixtureDiscovery -ReportPath $discoveryPath }
    $payload = Join-Path $directory 'fixture-payload'
    New-Item -ItemType Directory (Join-Path $payload 'dotnet/sdk/10.0.400'), (Join-Path $payload 'tests') | Out-Null
    $commit = 'a' * 40
    ('fixture_commit=' + $commit) | Set-Content (Join-Path $payload 'fixture-source.txt')
    'sdk fixture' | Set-Content (Join-Path $payload 'dotnet/dotnet.exe')
    'sdk vstest fixture' | Set-Content (Join-Path $payload 'dotnet/sdk/10.0.400/vstest.console.dll')
    'sdk datacollector fixture' | Set-Content (Join-Path $payload 'dotnet/sdk/10.0.400/datacollector.dll')
    '{"sdk":{"version":"10.0.400"}}' | Set-Content (Join-Path $payload 'global.json')
    foreach ($name in @('Denice.CrossPlatform.Tests.dll', 'Denice.CrossPlatform.Tests.runtimeconfig.json', 'testhost.dll',
        'xunit.runner.visualstudio.testadapter.dll', 'av_libglesv2.dll', 'libSkiaSharp.dll', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',
        'coverage.runsettings', 'coverlet.collector.dll', 'coverlet.core.dll')) {
        'test fixture' | Set-Content (Join-Path $payload ('tests/' + $name))
    }
    $entries = @(Get-ChildItem $payload -Recurse -File | ForEach-Object {
        [PSCustomObject]@{ path = $_.FullName.Substring($payload.Length + 1); sha256 = (Get-FileHash -Algorithm SHA256 $_.FullName).Hash }
    })
    $manifestPath = Join-Path $payload 'payload-sha256.json'
    $entries | ConvertTo-Json | Set-Content $manifestPath
    $verifyPayload = { Assert-DeniceFixturePayload -PayloadDirectory $payload -ExpectedCommit $commit }
    & $verifyPayload
    $passed++
    Assert-Rejected 'different fixture source commit' { Assert-DeniceFixturePayload -PayloadDirectory $payload -ExpectedCommit ('b' * 40) }
    'unlisted' | Set-Content (Join-Path $payload 'extra.txt')
    Assert-Rejected 'unlisted fixture file' $verifyPayload
    Remove-Item (Join-Path $payload 'extra.txt')
    @($entries + $entries[0]) | ConvertTo-Json | Set-Content $manifestPath
    Assert-Rejected 'duplicate fixture path' $verifyPayload
    '[]' | Set-Content $manifestPath
    Assert-Rejected 'empty fixture manifest' $verifyPayload
    $entries | ConvertTo-Json | Set-Content $manifestPath
    'modified sdk' | Set-Content (Join-Path $payload 'dotnet/dotnet.exe')
    Assert-Rejected 'changed fixture bytes' $verifyPayload
    'sdk fixture' | Set-Content (Join-Path $payload 'dotnet/dotnet.exe')
    $entries[0].path = '../outside'
    $entries | ConvertTo-Json | Set-Content $manifestPath
    Assert-Rejected 'escaping fixture path' $verifyPayload
    $entries[0].path = ''
    $entries | ConvertTo-Json | Set-Content $manifestPath
    Assert-Rejected 'empty fixture path' $verifyPayload
    Write-Host "$passed completion checks passed. Fixture bytes deliberately do not prove MP4 playback or GPU rendering."
} finally {
    Remove-Item -LiteralPath $directory -Recurse -Force
}
