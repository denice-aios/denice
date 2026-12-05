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

    /// <summary>Initializes a new instance of the <see cref="SpeechEndpoint"/> class; made only by the
    /// <see cref="SpeechEndpointMaker"/> registered in <see cref="Registration.Register"/>.</summary>
    /// <param name="bridge">The run's bridge.</param>
    /// <param name="token">The run's secret.</param>
    internal SpeechEndpoint(SpeechBridge bridge, string token)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentException.ThrowIfNullOrEmpty(token);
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
}
