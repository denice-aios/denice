// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>The production redirection probe: it patches nothing more, uses the system's endpoints, and observes no client.</summary>
internal sealed class WindowsRedirectionProbe : IWindowsRedirectionProbe
{
    private WindowsRedirectionProbe()
    {
    }

    /// <summary>Gets the probe that adds nothing.</summary>
    internal static IWindowsRedirectionProbe None { get; } = new WindowsRedirectionProbe();

    /// <inheritdoc />
    public void OnInstalled(PeImports cef)
    {
        // Production patches only the redirection's own slots.
    }

    /// <inheritdoc />
    public IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system, TimeProvider clock) => system;

    /// <inheritdoc />
    public IRedirectedClientObserver? ObserveClient(string device, RedirectedRing ring, TimeProvider clock) => null;
}
