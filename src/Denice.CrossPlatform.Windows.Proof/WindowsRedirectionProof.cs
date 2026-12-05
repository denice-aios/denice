// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The Windows audio redirection proof's probe: it patches the activation diagnostics (<see cref="ActivationDiagnostics"/>),
/// supplies the virtual render endpoint on hosts with none (<see cref="VirtualEndpointEnumerator"/>) and keeps each
/// redirected client's position history (<see cref="ClientHistory"/>) against the client's queue. It is registered in
/// this assembly's <see cref="Registration.Register"/>; a proof test registers that on its layer before it creates the
/// browser.
/// </summary>
internal sealed class WindowsRedirectionProof : IWindowsRedirectionProbe
{
    private readonly ConditionalWeakTable<RedirectedRing, ClientHistory> _clients = [];

    /// <summary>Initializes a new instance of the <see cref="WindowsRedirectionProof"/> class.</summary>
    internal WindowsRedirectionProof()
    {
    }

    /// <inheritdoc />
    public void OnInstalled(PeImports cef) => ActivationDiagnostics.Install(cef);

    /// <inheritdoc />
    public IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system) => new VirtualEndpointEnumerator(system);

    /// <inheritdoc />
    public void OnClientCreated(string device, RedirectedRing client) => _clients.AddOrUpdate(client, new ClientHistory(device, client));

    /// <inheritdoc />
    public void OnClientStopped(RedirectedRing client) => History(client)?.Stopped();

    /// <inheritdoc />
    public void OnClientReset(RedirectedRing client) => History(client)?.Reset();

    /// <inheritdoc />
    public void OnClientReleased(RedirectedRing client, ReadOnlySpan<float> left, ReadOnlySpan<float> right) => History(client)?.Released(left, right);

    /// <inheritdoc />
    public void OnClientPosition(RedirectedRing client, long position, long counter) => History(client)?.Position(position, counter);

    private ClientHistory? History(RedirectedRing client) => _clients.TryGetValue(client, out ClientHistory? history) ? history : null;
}
