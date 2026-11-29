// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test WebSocket endpoint: it answers each message with "echo:" and the message, or "length:" and its length for a
/// message longer than 64 characters, and records in its <see cref="Log"/> how each connection ended.
/// </summary>
internal sealed class RecordingEndpoint : IApplicationEndpoint
{
    private readonly Log _log;

    private RecordingEndpoint(string name, string token, IReadOnlyCollection<string> origins, Log log)
    {
        Name = name;
        Token = token;
        AllowedOrigins = origins;
        _log = log;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public string Token { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<string> AllowedOrigins { get; }

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Any failure after cancellation is how a cancelled connection ends; it is recorded as cancelled.")]
    public async Task RunAsync(IApplicationConnection connection, CancellationToken cancellation)
    {
        _log.Connected();
        try
        {
            while (await connection.ReceiveAsync(cancellation).ConfigureAwait(false) is { } message)
            {
                string reply = message.Length > 64 ? "length:" + message.Length : "echo:" + message;
                await connection.SendAsync(reply, cancellation).ConfigureAwait(false);
            }

            _log.PeerClosed.TrySetResult();
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            _log.Cancelled.TrySetResult();
        }
    }

    /// <summary>Creates the endpoint.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="token">Its token.</param>
    /// <param name="origins">The origins it allows.</param>
    /// <param name="log">Where it records its connections.</param>
    /// <returns>The endpoint.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Contract fakes are handed back through their interface (DN0004).")]
    internal static IApplicationEndpoint Create(string name, string token, IReadOnlyCollection<string> origins, Log log) => new RecordingEndpoint(name, token, origins, log);

    /// <summary>What the endpoint saw.</summary>
    internal sealed class Log
    {
        private int _connections;

        /// <summary>Gets the connections accepted so far.</summary>
        internal int Connections => Volatile.Read(ref _connections);

        /// <summary>Gets a task completed once a connection ended because its token was cancelled.</summary>
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets a task completed once a connection's peer closed it.</summary>
        internal TaskCompletionSource PeerClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Connected() => Interlocked.Increment(ref _connections);
    }
}
