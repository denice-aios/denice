// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// An accepted WebSocket as an <see cref="IApplicationConnection"/>: text messages only, each at most
/// <see cref="MessageLimit"/> bytes. A binary message, a larger message or text that is not UTF-8 closes the connection with
/// its WebSocket close status, and the receive then answers null, as when the peer closes. <see cref="RunAsync"/> hands one
/// accepted socket to an endpoint, over a connection the registered <see cref="ApplicationConnectionMaker"/> makes.
/// </summary>
internal sealed class WebSocketApplicationConnection : IApplicationConnection, IDisposable
{
    /// <summary>The largest message accepted, in bytes (1 MiB).</summary>
    internal const int MessageLimit = 1024 * 1024;

    private const int ReceiveBlock = 16 * 1024;
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(1);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly byte[] _block = new byte[ReceiveBlock];

    /// <summary>
    /// Initializes a new instance of the <see cref="WebSocketApplicationConnection"/> class over an accepted socket. Made
    /// only in the assembly's Register method, by the <see cref="ApplicationConnectionMaker"/> it registers.
    /// </summary>
    /// <param name="socket">The accepted socket, owned by the request.</param>
    internal WebSocketApplicationConnection(WebSocket socket) => _socket = socket;

    /// <inheritdoc />
    public async ValueTask<string?> ReceiveAsync(CancellationToken cancellation)
    {
        var message = new ArrayBufferWriter<byte>(ReceiveBlock);
        while (true)
        {
            ValueWebSocketReceiveResult part = await _socket.ReceiveAsync(_block.AsMemory(), cancellation).ConfigureAwait(false);
            switch (part.MessageType)
            {
                case WebSocketMessageType.Close:
                    await CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty).ConfigureAwait(false);
                    return null;
                case WebSocketMessageType.Binary:
                    await CloseAsync(WebSocketCloseStatus.InvalidMessageType, "text messages only").ConfigureAwait(false);
                    return null;
            }

            if (message.WrittenCount + part.Count > MessageLimit)
            {
                await CloseAsync(WebSocketCloseStatus.MessageTooBig, "a message is limited to 1 MiB").ConfigureAwait(false);
                return null;
            }

            message.Write(_block.AsSpan(0, part.Count));
            if (!part.EndOfMessage)
            {
                continue;
            }

            try
            {
                return StrictUtf8.GetString(message.WrittenSpan);
            }
            catch (DecoderFallbackException)
            {
                await CloseAsync(WebSocketCloseStatus.InvalidPayloadData, "text must be UTF-8").ConfigureAwait(false);
                return null;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask SendAsync(string message, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(message);
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        await _sending.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _ = _sending.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _sending.Dispose();

    /// <summary>
    /// Runs an endpoint on an accepted socket until the endpoint finishes, then closes the socket. A cancelled token
    /// aborts the socket at once.
    /// </summary>
    /// <param name="socket">The accepted socket, owned by the request.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="cancellation">Cancelled on detach, when the request is aborted or when the attempt stops.</param>
    /// <returns>A task that completes once the endpoint has finished and the socket is closed or aborted.</returns>
    internal static Task RunAsync(WebSocket socket, IApplicationEndpoint endpoint, CancellationToken cancellation) =>
        ServiceLookup.Get<ApplicationConnectionMaker>()(socket).ServeAsync(endpoint, cancellation);

    /// <summary>Runs an endpoint on this connection until it finishes, then closes the socket and disposes the connection.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="cancellation">Aborts the socket at once when cancelled.</param>
    /// <returns>A task that completes once the endpoint has finished and the socket is closed or aborted.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "An endpoint's failure ends only its own connection; the attempt keeps serving.")]
    internal async Task ServeAsync(IApplicationEndpoint endpoint, CancellationToken cancellation)
    {
        using (this)
        {
            await using (cancellation.Register(_socket.Abort).ConfigureAwait(false))
            {
                try
                {
                    await endpoint.RunAsync(this, cancellation).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // The connection ends below; the attempt and the endpoint's other connections are unaffected.
                }

                await CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Sends the closing frame with a status, after any send in progress, within one second, unless one was sent already; a
    /// socket that cannot close in time, or was aborted, is aborted.
    /// </summary>
    /// <param name="status">The close status.</param>
    /// <param name="description">The close reason.</param>
    /// <returns>A task that completes once the closing frame is sent or the socket is aborted.</returns>
    private async Task CloseAsync(WebSocketCloseStatus status, string description)
    {
        using var limit = new CancellationTokenSource(CloseLimit, ServiceLookup.Get<TimeProvider>());
        try
        {
            await _sending.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                switch (_socket.State)
                {
                    case WebSocketState.Open or WebSocketState.CloseReceived:
                        await _socket.CloseOutputAsync(status, description, limit.Token).ConfigureAwait(false);
                        return;
                    case WebSocketState.CloseSent or WebSocketState.Closed:
                        return;
                }
            }
            finally
            {
                _ = _sending.Release();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // The peer is gone or too slow; the socket is aborted below.
        }

        _socket.Abort();
    }
}
