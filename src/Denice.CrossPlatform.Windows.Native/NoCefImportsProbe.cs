// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The production import probe: it patches nothing more and uses the system's endpoints.</summary>
internal sealed class NoCefImportsProbe : ICefImportsProbe
{
    /// <summary>Initializes a new instance of the <see cref="NoCefImportsProbe"/> class.</summary>
    internal NoCefImportsProbe()
    {
    }

    /// <inheritdoc />
    public void OnInstalled(PeImports cef)
    {
        // Production patches only the redirection's own slots.
    }

    /// <inheritdoc />
    public IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system, ICefAudioSink sink) => system;
}
