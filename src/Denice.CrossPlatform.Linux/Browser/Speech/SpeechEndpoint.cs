// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The speech bridge as the application server's WebSocket endpoint "speech" for one run: it allows only the pinned
/// extension's origin with the run's token, and hands each accepted connection to the bridge.
/// </summary>
internal sealed class SpeechEndpoint : IApplicationEndpoint
{
    private readonly SpeechBridge _bridge;

    private SpeechEndpoint(SpeechBridge bridge, string token)
    {
        _bridge = bridge;
        Token = token;
    }

    /// <inheritdoc />
    public string Name => SpeechBridge.EndpointName;

    /// <inheritdoc />
    public string Token { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<string> AllowedOrigins { get; } = [SpeechExtension.Origin];

    /// <inheritdoc />
    public bool AllowsApplicationPage => false;

    /// <inheritdoc />
    public Task RunAsync(IApplicationConnection connection, CancellationToken cancellation) => _bridge.RunAsync(connection, cancellation);

    /// <summary>Creates the endpoint.</summary>
    /// <param name="bridge">The speech bridge.</param>
    /// <param name="token">The run's secret.</param>
    /// <returns>The endpoint.</returns>
    internal static IApplicationEndpoint Create(SpeechBridge bridge, string token)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentException.ThrowIfNullOrEmpty(token);
        return new SpeechEndpoint(bridge, token);
    }
}
