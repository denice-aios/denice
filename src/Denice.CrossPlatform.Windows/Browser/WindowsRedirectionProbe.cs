// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>The production client probe: it observes no client.</summary>
internal sealed class WindowsRedirectionProbe : IWindowsRedirectionProbe
{
    /// <summary>Initializes a new instance of the <see cref="WindowsRedirectionProbe"/> class.</summary>
    internal WindowsRedirectionProbe()
    {
    }

    /// <inheritdoc />
    public void OnClientCreated(string device, RedirectedRing client)
    {
        // Production observes no client.
    }

    /// <inheritdoc />
    public void OnClientStopped(RedirectedRing client)
    {
        // Production observes no client.
    }

    /// <inheritdoc />
    public void OnClientReset(RedirectedRing client)
    {
        // Production observes no client.
    }

    /// <inheritdoc />
    public void OnClientReleased(RedirectedRing client, ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        // Production observes no client.
    }

    /// <inheritdoc />
    public void OnClientPosition(RedirectedRing client, long position, long counter)
    {
        // Production observes no client.
    }
}
