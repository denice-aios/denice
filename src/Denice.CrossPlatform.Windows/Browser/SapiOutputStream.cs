// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The ISpStreamFormat page speech is rendered into: Chromium's real SAPI voice receives it through
/// ISpVoice::SetOutput(stream, FALSE). Its format is 48 kHz 16-bit mono, so the samples enter the mixer's speech queue
/// without conversion. Write returns only once the mixer has played all but one period of what is queued, so SAPI's
/// word and end events trail playout by at most one mixer period.
/// </summary>
[GeneratedComClass]
internal sealed partial class SapiOutputStream : ISpStreamFormat
{
    private const int PeriodFrames = 480;

    // STATSTG on 64-bit: 80 bytes, the size field (cbSize) at offset 8.
    private const int StatisticsBytes = 80;
    private const int StatisticsSizeOffset = 8;
    private static readonly IComRuntime Com = ComNative.Com;
    private static readonly Guid WaveFormatEx = new("C31ADBAE-527F-4ff5-A230-F62BB61FF70C");
    private readonly MixerCore _mixer;
    private readonly TimeProvider _clock;
    private ulong _position;

    /// <summary>Initializes a new instance of the <see cref="SapiOutputStream"/> class.</summary>
    /// <param name="mixer">The mixer whose speech queue receives the samples.</param>
    /// <param name="clock">The injected clock that paces the backpressure.</param>
    internal SapiOutputStream(MixerCore mixer, TimeProvider clock)
    {
        _mixer = mixer;
        _clock = clock;
    }

    /// <inheritdoc />
    public int GetFormat(out Guid formatId, out nint format)
    {
        formatId = WaveFormatEx;
        format = ComNative.TaskFormat(MixerCore.SampleRate, 1, 16, false);
        AudioTrace.Count("ISpStreamFormat.GetFormat");
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Write(nint data, uint bytes, nint written)
    {
        int frames = (int)bytes / 2;
        float[] samples = new float[frames];
        ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(Com.Borrow<byte>(data, frames * 2));
        for (int frame = 0; frame < frames; frame++)
        {
            samples[frame] = PcmMath.S16ToFloat(pcm[frame]);
        }

        long end = _mixer.SpeechFramesQueued + frames;
        _mixer.QueueSpeech(samples);
        AudioTrace.Count("SAPI speech frames written", frames);
        long started = _clock.GetTimestamp();
        while (_mixer.SpeechFramesDone < end - PeriodFrames && _clock.GetElapsedTime(started) < TimeSpan.FromSeconds(5))
        {
            Task.Delay(TimeSpan.FromMilliseconds(1), _clock).GetAwaiter().GetResult();
        }

        _position += bytes;
        _ = Com.Store(written, bytes);

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Read(nint data, uint bytes, nint read) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Seek(long move, uint origin, nint position)
    {
        _ = Com.Store(position, _position);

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
        Span<byte> statistic = Com.Borrow<byte>(statistics, StatisticsBytes);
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
