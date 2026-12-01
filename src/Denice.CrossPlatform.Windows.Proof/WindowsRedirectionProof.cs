// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The Windows audio redirection proof's probe: it patches the activation diagnostics (<see cref="ActivationDiagnostics"/>),
/// supplies the virtual render endpoint on hosts with none (<see cref="VirtualEndpointEnumerator"/>) and keeps each
/// redirected client's position history (<see cref="ClientHistory"/>). A proof test installs it before it creates the browser.
/// </summary>
internal sealed class WindowsRedirectionProof : IWindowsRedirectionProbe
{
    private WindowsRedirectionProof()
    {
    }

    /// <inheritdoc />
    public void OnInstalled(PeImports cef) => ActivationDiagnostics.Install(cef);

    /// <inheritdoc />
    public IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system, TimeProvider clock) => new VirtualEndpointEnumerator(system, clock);

    /// <inheritdoc />
    public IRedirectedClientObserver? ObserveClient(string device, RedirectedRing ring, TimeProvider clock) => new ClientHistory(device, ring, clock);

    /// <summary>Installs the proof as the shipped redirection's probe; the redirection must not be installed yet.</summary>
    internal static void Install() => WindowsAudioRedirection.Probe = new WindowsRedirectionProof();
}
