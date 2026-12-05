// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Messages;

/// <summary>
/// The screen channel as the application server's WebSocket endpoint "screen" for one run: only the application page may
/// connect (the server attempt's own origin), with the run's token, and each accepted connection goes to the channel. It
/// is made by the registered <see cref="ScreenEndpointMaker"/>.
/// </summary>
internal sealed class ScreenEndpoint : IApplicationEndpoint
{
    private readonly ScreenChannel _channel;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScreenEndpoint"/> class. Made only in the assembly's Register method,
    /// by the <see cref="ScreenEndpointMaker"/> it registers.
    /// </summary>
    /// <param name="channel">The screen channel.</param>
    /// <param name="token">The run's secret.</param>
    internal ScreenEndpoint(ScreenChannel channel, string token)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentException.ThrowIfNullOrEmpty(token);
        _channel = channel;
        Token = token;
    }

    /// <inheritdoc />
    public string Name => ScreenChannel.EndpointName;

    /// <inheritdoc />
    public string Token { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<string> AllowedOrigins => [];

    /// <inheritdoc />
    public bool AllowsApplicationPage => true;

    /// <inheritdoc />
    public Task RunAsync(IApplicationConnection connection, CancellationToken cancellation) => _channel.RunAsync(connection, cancellation);
}
