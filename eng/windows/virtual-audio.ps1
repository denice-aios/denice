# Copyright (c) Denice.ai. All rights reserved.
# Gives a Windows GPU CI VM a sound device, so Denice's audio output starts there and the diagnostics video carries its
# sound (Tim: "we need these videos to have sound anyway"; the Azure VM has none). Run as SYSTEM on the VM through
# `az vm run-command invoke` by eng/windows-gpu-vm.sh start, after the VM is running and before its runner takes a job;
# the runner itself never gets administrator rights.
#
# Idempotent: it starts the Windows Audio services when they are stopped, installs the VB-CABLE virtual sound card only
# when it is not already there, and then requires a render endpoint. Every finding and action goes to the output (which
# run-command returns to the CI log) and to C:\ProgramData\Denice\virtual-audio.log (which the GPU job's machine
# inspection copies into its evidence). The last line is "virtual-audio: ready" only when Windows has a render endpoint.
#
# The driver: VB-CABLE Driver Pack 45 (driver 3.3.1.7) from VB-Audio (https://vb-audio.com/Cable/), donationware whose
# licence lets a single entity use it and copy the package as is; the zip is pinned by SHA-256. Its driver is signed by
# Microsoft (Windows Hardware Compatibility Publisher), which Windows' code integrity accepts; the script checks that
# signature before installing. VB-Audio's own setup installs it silently.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$CableUrl = 'https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip'
$CableSha256 = 'b950e39f01af1d04ea623c8f6d8eb9b6ea5c477c637295fabf20631c85116bfb'
$CableSigner = 'CN=Microsoft Windows Hardware Compatibility Publisher'
$HardwareId = 'VBAudioVACWDM'
$LogDirectory = Join-Path $env:ProgramData 'Denice'
$Log = Join-Path $LogDirectory 'virtual-audio.log'
$WorkDirectory = Join-Path $env:TEMP 'denice-virtual-audio'

New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null
Set-Content -Encoding UTF8 -Path $Log -Value "virtual-audio: $(Get-Date -Format o) on $env:COMPUTERNAME as $([Security.Principal.WindowsIdentity]::GetCurrent().Name)"

function Write-Log([string]$Line) {
    Write-Output "virtual-audio: $Line"
    Add-Content -Encoding UTF8 -Path $Log -Value "virtual-audio: $Line"
}

function Get-RenderEndpoints {
    @(Get-PnpDevice -Class AudioEndpoint -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'SWD\MMDEVAPI\{0.0.0.00000000}*' })
}

try {
    # Windows Server ships the audio services stopped, Audiosrv disabled; they start automatically from now on.
    foreach ($name in 'AudioEndpointBuilder', 'Audiosrv') {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
        Write-Log "found service $name $($service.State), start mode $($service.StartMode)"
        if ($service.StartMode -ne 'Auto') {
            Set-Service -Name $name -StartupType Automatic
            Write-Log "set $name to start automatically"
        }

        if ($service.State -ne 'Running') {
            Start-Service -Name $name
            Write-Log "started $name"
        }
    }

    $cable = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $HardwareId })
    if ($cable.Count -gt 0) {
        Write-Log "found the VB-CABLE sound card ($($cable[0].Status)); nothing to install"
    } else {
        Write-Log 'found no VB-CABLE sound card; installing VB-CABLE Driver Pack 45'
        New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null
        $zip = Join-Path $WorkDirectory 'VBCABLE_Driver_Pack45.zip'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $CableUrl -OutFile $zip -UseBasicParsing
        $actual = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
        if ($actual -ne $CableSha256) { throw "$CableUrl has SHA-256 $actual, not the pinned $CableSha256" }
        $files = Join-Path $WorkDirectory 'cable'
        Expand-Archive -Path $zip -DestinationPath $files -Force

        # Windows installs only a driver whose signature it accepts; checking first says so plainly when it would not.
        $signature = Get-AuthenticodeSignature (Join-Path $files 'vbaudio_cable64_win10.cat')
        $subject = if ($signature.SignerCertificate) { $signature.SignerCertificate.Subject } else { 'no signer' }
        Write-Log "driver catalog signature: $($signature.Status), signed by $subject"
        if ($signature.Status -ne 'Valid' -or -not $subject.StartsWith($CableSigner)) {
            throw "the VB-CABLE driver catalog is not validly signed by Microsoft ($($signature.Status), $subject)"
        }

        # The setup prints nothing; its exit code decides, and Windows' setup log says why an install failed.
        $setup = Start-Process -FilePath (Join-Path $files 'VBCABLE_Setup_x64.exe') -ArgumentList '-i', '-h' -Wait -PassThru
        Write-Log "VBCABLE_Setup_x64 -i -h exited $($setup.ExitCode)"
        if ($setup.ExitCode -ne 0) {
            $setupLog = Join-Path $env:windir 'INF\setupapi.dev.log'
            if (Test-Path $setupLog) {
                Get-Content -Tail 60 $setupLog | ForEach-Object { Write-Log "setupapi: $_" }
            }

            throw "the VB-CABLE setup could not install the driver (exit $($setup.ExitCode))"
        }

        Write-Log 'installed the VB-CABLE sound card'
    }

    # The endpoint appears once the audio services have enumerated the card.
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-RenderEndpoints).Count -eq 0) {
        if ((Get-Date) -gt $deadline) { throw 'Windows has no render endpoint 60 seconds after the audio services started' }
        Start-Sleep -Seconds 1
    }

    foreach ($endpoint in Get-RenderEndpoints) {
        Write-Log "render endpoint: $($endpoint.FriendlyName) ($($endpoint.Status))"
    }

    Write-Log 'ready'
} catch {
    Write-Log "FAILED: $($_.Exception.Message)"
    exit 1
}
