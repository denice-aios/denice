# Stage W1 of the Windows browser-audio redirection proof (windows-linux-audio-proof.md). Runs on a free GitHub-hosted
# Windows runner (windows-latest for win-x64, windows-11-arm for win-arm64) from the repository root. Hosted runners have
# no audio endpoint: the proof's mixer runs on the test-only timer-driven FakeMixerOutput and DENICE's redirected
# enumerator supplies one virtual default endpoint, so nothing reaches any device.
#
# Usage: pwsh eng/audio-proof/windows/run-proof.ps1 -Rid win-x64 -Out $env:RUNNER_TEMP/audio-proof
param(
    [Parameter(Mandatory = $true)][ValidateSet('win-x64', 'win-arm64')][string]$Rid,
    [Parameter(Mandatory = $true)][string]$Out
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
"OS: $([Environment]::OSVersion.VersionString); arch: $([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)" | Tee-Object "$Out/host.txt"
# Measurement context: render endpoints the system has (hosted runners are expected to have none).
Get-PnpDevice -Class AudioEndpoint -ErrorAction SilentlyContinue | Format-Table -AutoSize | Out-String | Tee-Object -Append "$Out/host.txt"
Get-Service -Name Audiosrv, AudioEndpointBuilder -ErrorAction SilentlyContinue | Format-Table -AutoSize | Out-String | Tee-Object -Append "$Out/host.txt"

$env:DENICE_AUDIO_PROOF_OUT = "$Out/evidence"
# Each pass's home is its cache folder (evidence/cache, evidence/reference/cache): the browser's cache and chromium.log
# are in the browser profile's folder there. chromium.log is kept beside the evidence and the cache removed.
# Media-element reference pass first, in its own test process (CEF runs once per process and mutes what it captures):
# no redirection; CEF's own audio capture records the media-element case after Chromium's fade, to
# evidence/reference/media-reference.f32. The redirected pass judges its media row against that capture only when the
# capture holds the element from its first sample; without it the row stays rejected.
dotnet test tests/Denice.CrossPlatform.Tests/Denice.CrossPlatform.Tests.csproj -c Release -r $Rid `
    -p:DeniceAudioRedirectionProof=true --filter Category=AudioRedirectionReference `
    --logger "console;verbosity=detailed" --logger "trx;LogFileName=$Out/audio-reference.trx" --blame `
    --diag "$Out/diag-reference/vstest.log" 2>&1 | Tee-Object "$Out/reference-test.log"
$referenceCode = $LASTEXITCODE
"reference test exit=$referenceCode" | Tee-Object "$Out/reference-exit.txt"
Get-ChildItem -Recurse -File -Filter chromium.log -ErrorAction SilentlyContinue "$Out/evidence/reference/cache" | Select-Object -First 1 | Copy-Item -Destination "$Out/reference-chromium.log"
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue "$Out/evidence/reference/cache"
if (Test-Path "$Out/evidence/reference/media-reference.f32") {
    $env:DENICE_AUDIO_PROOF_MEDIA_REFERENCE = "$Out/evidence/reference/media-reference.f32"
}

dotnet test tests/Denice.CrossPlatform.Tests/Denice.CrossPlatform.Tests.csproj -c Release -r $Rid `
    -p:DeniceAudioRedirectionProof=true --filter Category=AudioRedirectionProof `
    --logger "console;verbosity=detailed" --logger "trx;LogFileName=$Out/audio-proof.trx" --blame `
    --diag "$Out/diag/vstest.log" 2>&1 | Tee-Object "$Out/test.log"
$code = $LASTEXITCODE
"test exit=$code" | Tee-Object "$Out/test-exit.txt"
Get-ChildItem -Recurse -File -Filter chromium.log -ErrorAction SilentlyContinue "$Out/evidence/cache" | Select-Object -First 1 | Copy-Item -Destination "$Out/chromium.log"
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue "$Out/evidence/cache"
if ($code -eq 0) { $code = $referenceCode }
exit $code
