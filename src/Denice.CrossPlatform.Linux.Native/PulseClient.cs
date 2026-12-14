// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The <see cref="IPulseClient"/> task over DENICE's own libpulse owner (<see cref="IPulseAudio"/>): the connection
/// (<see cref="PulseConnection"/>) and its playback streams (<see cref="PulseClientPlayback"/>). Every call into the
/// context is made with the mainloop locked. It makes no native call of its own. Made only in
/// <see cref="Registration.Register"/>.
/// </summary>
internal sealed class PulseClient : IPulseClient
{
    /// <summary>Initializes a new instance of the <see cref="PulseClient"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal PulseClient()
    {
    }

    /// <inheritdoc />
    public Handle? Connect(string clientName, TimeProvider clock) =>
        PulseConnection.TryOpen(clientName, clock) is { } connection ? new PulseClientConnection(connection) : null;

    /// <inheritdoc />
    public void Disconnect(Handle connection) => OwnHandles.Value<PulseClientConnection, PulseConnection>(connection).Close();

    /// <inheritdoc />
    public Handle OpenPlayback(Handle connection, PulsePlayback playback, IPulsePlaybackSource source, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(playback);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clock);
        PulseConnection owner = OwnHandles.Value<PulseClientConnection, PulseConnection>(connection);
        IPulseAudio pulse = ServiceLookup.Get<IPulseAudio>();
        var stream = new PulseClientPlayback(owner, playback, source);
        try
        {
            owner.Locked(() =>
            {
                stream.Stream = owner.NewStream(playback.StreamName, checked((byte)playback.Channels));
                pulse.StreamSetWriter(stream.Stream, stream);
                PulseBufferLengths lengths = playback.Buffer;
                var attributes = new PulseBufferAttributes { MaximumLength = lengths.MaximumLength, TargetLength = lengths.TargetLength, Prebuffer = lengths.Prebuffer, MinimumRequest = lengths.MinimumRequest, FragmentSize = lengths.FragmentSize };
                if (pulse.StreamConnectPlayback(stream.Stream, in attributes, PulseNative.AdjustLatency) < 0)
                {
                    throw new InvalidOperationException($"DENICE's playback stream \"{playback.StreamName}\" could not connect to the default sink.");
                }
            });
            int state = -1;
            owner.WaitUntil(
                () =>
                {
                    state = pulse.StreamGetState(stream.Stream);
                    return state is PulseNative.StreamReady or PulseNative.StreamFailed;
                },
                clock,
                $"the playback stream \"{playback.StreamName}\"");
            if (state != PulseNative.StreamReady)
            {
                throw new InvalidOperationException($"DENICE's playback stream \"{playback.StreamName}\" failed (state {state}, context error {pulse.ContextErrno(owner.Context)}).");
            }

            return new PulseClientStream(stream);
        }
        catch
        {
            Close(stream);
            throw;
        }
    }

    /// <inheritdoc />
    public void CloseStream(Handle stream) => Close(OwnHandles.Value<PulseClientStream, PulseClientPlayback>(stream));

    private static void Close(PulseClientPlayback stream)
    {
        if (stream.Stream == 0)
        {
            return;
        }

        stream.Connection.Locked(() =>
        {
            _ = ServiceLookup.Get<IPulseAudio>().StreamDisconnect(stream.Stream);
            ServiceLookup.Get<IPulseAudio>().StreamUnref(stream.Stream);
        });
        stream.Stream = 0;
    }
}
