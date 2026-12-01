// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Denice.TestHelpers;

/// <summary>
/// Reads one channel's items in order for a single reader whose wait may be cancelled, without ever losing an item. The
/// channel read itself takes no cancellation token: on .NET 10 a channel read whose token is cancelled while the read
/// registers ends as cancelled and is still handed the next written item, which is then lost (dotnet/runtime#132230).
/// Only the wait is cancelled; a read still pending then is kept and finished by the next call. Once the release/10.0
/// backport of that fix (dotnet/runtime#135891) ships, callers can read the channel with their token directly.
/// </summary>
/// <typeparam name="T">The item type.</typeparam>
public sealed class PendingChannelRead<T>
{
    private readonly ChannelReader<T> reader;
    private Task<T>? pending;

    /// <summary>Initializes a new instance of the <see cref="PendingChannelRead{T}"/> class.</summary>
    /// <param name="reader">The channel's reader; nothing else may read it.</param>
    public PendingChannelRead(ChannelReader<T> reader) => this.reader = reader ?? throw new ArgumentNullException(nameof(reader));

    /// <summary>Reads the next item; a cancelled wait leaves the read pending for the next call.</summary>
    /// <param name="cancellation">Ends the wait, not the read.</param>
    /// <returns>The item.</returns>
    public async Task<T> ReadAsync(CancellationToken cancellation)
    {
        Task<T> read = pending ??= reader.ReadAsync(CancellationToken.None).AsTask();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancellation.Register(() => cancelled.TrySetCanceled(cancellation)))
        {
            if (await Task.WhenAny(read, cancelled.Task).ConfigureAwait(false) != read)
            {
                cancellation.ThrowIfCancellationRequested();
            }
        }

        pending = null;
        return await read.ConfigureAwait(false);
    }
}
