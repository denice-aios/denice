// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Tests;

/// <summary>What a <see cref="RecordingEndpoint"/> saw.</summary>
public sealed class EndpointLog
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
