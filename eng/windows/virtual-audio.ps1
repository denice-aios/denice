# Copyright (c) Denice.ai. All rights reserved.
# Gives a Windows GPU CI VM a sound device, so Denice's audio output starts there and the diagnostics video carries its
# sound (Tim: "we need these videos to have sound anyway"; the Azure VM has none). Run as SYSTEM on the VM through
# `az vm run-command invoke` by eng/windows-gpu-vm.sh start, after the VM is running and before its runner takes a job;
# the runner itself never gets administrator rights.
#
# Idempotent: it starts the Windows Audio services when they are stopped, installs the Scream virtual sound card only
# when it is not already there, and then requires a render endpoint. Every finding and action goes to the output (which
# run-command returns to the CI log) and to C:\ProgramData\Denice\virtual-audio.log (which the GPU job's machine
# inspection copies into its evidence). The last line is "virtual-audio: ready" only when Windows has a render endpoint.
#
# The driver: Scream 4.0 (https://github.com/duncanthrax/scream, MS-PL), a virtual sound card; the release zip is pinned
# by SHA-256. It sends what it plays as UDP multicast on the local network, where nothing listens.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ScreamUrl = 'https://github.com/duncanthrax/scream/releases/download/4.0/Scream4.0.zip'
$ScreamSha256 = 'fa33e25f9a46c61e4e0cd83362c51c3d2a45c6fe4091aad7507e240e40f1a520'
$HardwareId = '*Scream'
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

    $scream = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $HardwareId })
    if ($scream.Count -gt 0) {
        Write-Log "found the Scream sound card ($($scream[0].Status)); nothing to install"
    } else {
        Write-Log 'found no Scream sound card; installing Scream 4.0'
        New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null
        $zip = Join-Path $WorkDirectory 'Scream4.0.zip'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $ScreamUrl -OutFile $zip -UseBasicParsing
        $actual = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
        if ($actual -ne $ScreamSha256) { throw "$ScreamUrl has SHA-256 $actual, not the pinned $ScreamSha256" }
        $files = Join-Path $WorkDirectory 'scream'
        Expand-Archive -Path $zip -DestinationPath $files -Force
        $driver = Join-Path $files 'Install\driver\x64'

        # The driver is signed by its author, not Microsoft: with its signer in TrustedPublisher Windows installs it
        # without asking on a desktop nobody answers.
        $signer = (Get-AuthenticodeSignature (Join-Path $driver 'scream.cat')).SignerCertificate
        if ($null -eq $signer) { throw 'the Scream driver catalog carries no signature' }
        $store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPublisher', 'LocalMachine')
        $store.Open('ReadWrite')
        try {
            if (-not ($store.Certificates | Where-Object { $_.Thumbprint -eq $signer.Thumbprint })) {
                $store.Add($signer)
                Write-Log "trusted the driver's signer $($signer.Subject) ($($signer.Thumbprint))"
            }
        } finally {
            $store.Close()
        }

        $devcon = Join-Path $files 'Install\helpers\devcon-x64.exe'
        # devcon reports on stderr too; under 'Stop' PowerShell would throw on its first stderr line and lose the rest,
        # so its whole output is kept and its exit code decides.
        $ErrorActionPreference = 'Continue'
        $output = & $devcon install (Join-Path $driver 'Scream.inf') $HardwareId 2>&1 | Out-String
        $exit = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        Write-Log ("devcon: " + $output.Trim())
        if ($exit -ne 0) {
            # Windows writes why a driver install failed to the setup log, not to devcon's output.
            $setupLog = Join-Path $env:windir 'INF\setupapi.dev.log'
            if (Test-Path $setupLog) {
                Get-Content -Tail 60 $setupLog | ForEach-Object { Write-Log "setupapi: $_" }
            }

            throw "devcon could not install the Scream driver (exit $exit)"
        }
        Write-Log 'installed the Scream sound card'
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
