// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The Windows audio redirection proof's import probe: once libcef.dll's imports are redirected it patches the activation
/// probe (<see cref="ActivationProof"/>), and it supplies the virtual render endpoint on hosts with none
/// (<see cref="VirtualEndpointEnumerator"/>). It is registered in this assembly's <see cref="Registration.Register"/>.
/// </summary>
internal sealed class CefImportsProof : ICefImportsProbe
{
    /// <summary>Initializes a new instance of the <see cref="CefImportsProof"/> class.</summary>
    internal CefImportsProof()
    {
    }

    /// <inheritdoc />
    public void OnInstalled(PeImports cef) => ActivationProof.Install(cef);

    /// <inheritdoc />
    public IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system, ICefAudioSink sink) => new VirtualEndpointEnumerator(system, sink);
}
