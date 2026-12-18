// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The ISpStreamFormat page speech is rendered into: Chromium's real SAPI voice receives it through
/// ISpVoice::SetOutput(stream, FALSE). Its format is 16-bit mono at the mixer's rate, so the samples enter the mixer's
/// speech queue without rate conversion. Each Write goes to the sink, which returns only once the mixer has played all but
/// one period of what is queued, so SAPI's word and end events trail playout by at most one mixer period.
/// </summary>
/// <param name="sink">The redirection's sink, which queues the speech.</param>
[GeneratedComClass]
internal sealed partial class SapiOutputStream(ICefAudioSink sink) : ISpStreamFormat
{
    // STATSTG on 64-bit: 80 bytes, the size field (cbSize) at offset 8.
    private const int StatisticsBytes = 80;
    private const int StatisticsSizeOffset = 8;
    private static readonly Guid WaveFormatEx = new("C31ADBAE-527F-4ff5-A230-F62BB61FF70C");
    private ulong _position;

    /// <inheritdoc />
    public int GetFormat(out Guid formatId, out nint format)
    {
        formatId = WaveFormatEx;
        format = ServiceLookup.Get<IComShapes>().TaskFormat(sink.SampleRate, 1, 16, false);
        sink.Count("ISpStreamFormat.GetFormat", 1);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Write(nint data, uint bytes, nint written)
    {
        int frames = (int)bytes / 2;
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        sink.WriteSpeech(MemoryMarshal.Cast<byte, short>(com.Borrow<byte>(data, frames * 2)));
        _position += bytes;
        _ = com.Store(written, bytes);

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Read(nint data, uint bytes, nint read) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Seek(long move, uint origin, nint position)
    {
        _ = ServiceLookup.Get<IComRuntime>().Store(position, _position);

        return move == 0 ? ComNative.Ok : ComNative.NotImplemented;
    }

    /// <inheritdoc />
    public int SetSize(ulong size) => ComNative.Ok;

    /// <inheritdoc />
    public int CopyTo(nint target, ulong bytes, nint read, nint written) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Commit(uint flags) => ComNative.Ok;

    /// <inheritdoc />
    public int Revert() => ComNative.NotImplemented;

    /// <inheritdoc />
    public int LockRegion(ulong offset, ulong bytes, uint kind) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int UnlockRegion(ulong offset, ulong bytes, uint kind) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Stat(nint statistics, uint flags)
    {
        Span<byte> statistic = ServiceLookup.Get<IComRuntime>().Borrow<byte>(statistics, StatisticsBytes);
        statistic.Clear();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(statistic[StatisticsSizeOffset..], _position);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Clone(out nint clone)
    {
        clone = 0;
        return ComNative.NotImplemented;
    }
}
