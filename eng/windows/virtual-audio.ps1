# Copyright (c) Denice.ai. All rights reserved.
# A virtual audio output for the Windows GPU VM's diagnostics run, which records Denice's sound (Tim: "we need these videos
# to have sound anyway"). The Azure VM has no sound device, so Denice's audio output cannot start on it. This adds one for
# the run and takes it away after, so the VM is left as it was and no other run sees it:
#
#   virtual-audio.ps1 -Action Install -WorkDirectory <dir>   starts the Windows Audio service, trusts the driver's
#                                                            signer, installs the Scream virtual sound card and waits
#                                                            until Windows has a default render endpoint; writes
#                                                            <dir>/state.json with what it changed
#   virtual-audio.ps1 -Action Remove -WorkDirectory <dir>    undoes exactly what state.json records
#
# Both are idempotent: Install with Scream already present changes nothing; Remove with no state.json does nothing.
# The driver: Scream 4.0 (https://github.com/duncanthrax/scream, MS-PL), a virtual sound card that sends what it plays
# as UDP multicast on the local network (nothing listens on the VM's network). The release zip is pinned by SHA-256.
# Needs an elevated session (driver installation).
param(
    [Parameter(Mandatory = $true)][ValidateSet('Install', 'Remove')][string]$Action,
    [Parameter(Mandatory = $true)][string]$WorkDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ScreamUrl = 'https://github.com/duncanthrax/scream/releases/download/4.0/Scream4.0.zip'
$ScreamSha256 = 'fa33e25f9a46c61e4e0cd83362c51c3d2a45c6fe4091aad7507e240e40f1a520'
$HardwareId = '*Scream'
$State = Join-Path $WorkDirectory 'state.json'

function Get-RenderEndpoints {
    @(Get-PnpDevice -Class AudioEndpoint -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'SWD\MMDEVAPI\{0.0.0.00000000}*' })
}

function Get-ScreamDevices {
    @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $HardwareId })
}

if ($Action -eq 'Install') {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'virtual-audio: installing the virtual sound card needs an elevated session; this runner session is not elevated.'
    }

    New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null
    $changes = [ordered]@{ services = @(); certificate = $null; driverInf = $null; device = $false }

    # Windows Server ships the audio services stopped (and Audiosrv disabled): start them for this session, remembering how
    # they were, so Remove puts them back.
    foreach ($name in 'AudioEndpointBuilder', 'Audiosrv') {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
        if ($service.State -ne 'Running') {
            $changes.services += [ordered]@{ name = $name; startMode = $service.StartMode; state = $service.State }
            if ($service.StartMode -eq 'Disabled') { Set-Service -Name $name -StartupType Manual }
            Start-Service -Name $name
        }
    }

    if ((Get-ScreamDevices).Count -eq 0) {
        $zip = Join-Path $WorkDirectory 'Scream4.0.zip'
        Invoke-WebRequest -Uri $ScreamUrl -OutFile $zip -UseBasicParsing
        $actual = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
        if ($actual -ne $ScreamSha256) { throw "virtual-audio: $ScreamUrl has SHA-256 $actual, not the pinned $ScreamSha256." }
        $files = Join-Path $WorkDirectory 'scream'
        Expand-Archive -Path $zip -DestinationPath $files -Force
        $driver = Join-Path $files 'Install\driver\x64'

        # The driver is signed by its author, not by Microsoft: without its signer in TrustedPublisher Windows asks on the
        # desktop before installing, which nobody answers here.
        $signer = (Get-AuthenticodeSignature (Join-Path $driver 'scream.cat')).SignerCertificate
        if ($null -eq $signer) { throw 'virtual-audio: the Scream driver catalog carries no signature.' }
        $store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPublisher', 'LocalMachine')
        $store.Open('ReadWrite')
        try {
            if (-not ($store.Certificates | Where-Object { $_.Thumbprint -eq $signer.Thumbprint })) {
                $store.Add($signer)
                $changes.certificate = $signer.Thumbprint
            }
        } finally {
            $store.Close()
        }

        $before = @(Get-WindowsDriver -Online | ForEach-Object Driver)
        $devcon = Join-Path $files 'Install\helpers\devcon-x64.exe'
        & $devcon install (Join-Path $driver 'Scream.inf') $HardwareId
        if ($LASTEXITCODE -ne 0) { throw "virtual-audio: devcon could not install the Scream driver (exit $LASTEXITCODE)." }
        $changes.device = $true
        $changes.driverInf = @(Get-WindowsDriver -Online | Where-Object { $_.Driver -notin $before -and $_.OriginalFileName -like '*scream.inf' } | ForEach-Object Driver) | Select-Object -First 1
    }

    $changes | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $State

    # The endpoint appears once the audio services have enumerated the new card.
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-RenderEndpoints).Count -eq 0) {
        if ((Get-Date) -gt $deadline) { throw 'virtual-audio: Windows has no render endpoint 60 seconds after the Scream driver was installed.' }
        Start-Sleep -Seconds 1
    }

    Get-RenderEndpoints | Format-Table -AutoSize Status, FriendlyName, InstanceId | Out-String -Width 200 | Write-Output
    return
}

if (-not (Test-Path $State)) {
    Write-Output 'virtual-audio: nothing was installed; nothing to remove.'
    return
}

$changes = Get-Content -Raw $State | ConvertFrom-Json
if ($changes.device) {
    $devcon = Join-Path $WorkDirectory 'scream\Install\helpers\devcon-x64.exe'
    & $devcon remove $HardwareId
    if ($LASTEXITCODE -ne 0) { throw "virtual-audio: devcon could not remove the Scream device (exit $LASTEXITCODE)." }
}

if ($changes.driverInf) {
    & pnputil.exe /delete-driver $changes.driverInf /uninstall /force
    if ($LASTEXITCODE -ne 0) { throw "virtual-audio: pnputil could not delete driver package $($changes.driverInf) (exit $LASTEXITCODE)." }
}

if ($changes.certificate) {
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPublisher', 'LocalMachine')
    $store.Open('ReadWrite')
    try {
        $store.Certificates | Where-Object { $_.Thumbprint -eq $changes.certificate } | ForEach-Object { $store.Remove($_) }
    } finally {
        $store.Close()
    }
}

# Back to how the services were, in reverse order of starting them.
$services = @($changes.services)
[array]::Reverse($services)
foreach ($service in $services) {
    if ($service.state -ne 'Running') { Stop-Service -Name $service.name -Force }
    if ($service.startMode -eq 'Disabled') { Set-Service -Name $service.name -StartupType Disabled }
}

Remove-Item -Force $State
Write-Output 'virtual-audio: the Scream device, its driver package, its signer and the audio services are back as they were.'
