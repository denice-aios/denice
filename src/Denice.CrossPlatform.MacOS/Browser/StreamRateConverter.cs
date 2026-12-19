// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// Turns one Chromium stream at its own rate and channel layout into 48 kHz stereo for the mixer (approved per-stream
/// conversion amendment). Channels are folded to stereo first; a stream at another rate is then converted with
/// AudioToolbox's AudioConverter (<see cref="IAudioToolbox"/>), which pulls this converter's folded frames from its input
/// procedure (a <see cref="ConverterInputMaker"/> input over this state). Everything the render thread touches is
/// allocated here, on the control thread. It is plain state: it holds no service and gets the toolbox where it uses it.
/// </summary>
internal sealed class StreamRateConverter : IDisposable
{
    private const int MaximumFrames = 4096;
    private const float Half = 0.70710678f;
    private readonly RedirectedStream _stream;
    private readonly float[] _leftGains;
    private readonly float[] _rightGains;
    private readonly RenderBufferList _folded = new(2, MaximumFrames);
    private readonly RenderBufferList _output = new(2, MaximumFrames);
    private readonly OpenedConverter? _converter;
    private ulong _hostTime;
    private double _sampleTime;

    private StreamRateConverter(RedirectedStream stream, float[] leftGains, float[] rightGains)
    {
        _stream = stream;
        _leftGains = leftGains;
        _rightGains = rightGains;
        double rate = stream.Format.SampleRate;

        // Got here, on the control thread, so the render thread's pulls reach it with ServiceLookup.Remembered and never
        // build it there.
        IAudioToolbox toolbox = ServiceLookup.Get<IAudioToolbox>();
        if (Math.Abs(rate - IMixer.SampleRate) > 0.5)
        {
            int status = toolbox.CreateConverter(rate, IMixer.SampleRate, ServiceLookup.Get<ConverterInputMaker>()(this), out _converter);
            if (status != 0)
            {
                throw new RedirectionException($"AudioConverterNew failed for {rate} Hz: OSStatus {status}.");
            }
        }
    }

    /// <summary>Gets the stream's input rate.</summary>
    internal double SourceRate => _stream.Format.SampleRate;

    /// <summary>Gets the stream's channel count.</summary>
    internal uint Channels => (uint)_leftGains.Length;

    /// <summary>Gets a value indicating whether the stream is resampled (otherwise only folded to stereo).</summary>
    internal bool Resamples => _converter is not null;

    /// <summary>Gets the converter's reported leading priming frames, measured from kAudioConverterPrimeInfo.</summary>
    internal int PrimeLeadingFrames => _converter?.PrimeLeadingFrames ?? 0;

    /// <summary>Gets the converter's reported trailing priming frames.</summary>
    internal int PrimeTrailingFrames => _converter?.PrimeTrailingFrames ?? 0;

    /// <summary>Gets the stream frames Chromium has delivered so far.</summary>
    internal long SourceFrames => (long)_sampleTime;

    /// <summary>Gets the left output for the last pull.</summary>
    internal Span<float> Left => _output.Channel(0);

    /// <summary>Gets the right output for the last pull.</summary>
    internal Span<float> Right => _output.Channel(1);

    /// <summary>Gets the layout that was folded to its first two channels because it is not understood, if any.</summary>
    internal string? UnknownLayout { get; private init; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_converter is not null)
        {
            ServiceLookup.Get<IAudioToolbox>().DisposeConverter(_converter.Converter);
        }
    }

    /// <summary>Whether a stream needs a converter: anything but 48 kHz stereo.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>Whether to build one.</returns>
    internal static bool IsNeeded(RedirectedStream stream) =>
        Math.Abs(stream.Format.SampleRate - IMixer.SampleRate) > 0.5 || stream.Format.ChannelsPerFrame != 2;

    /// <summary>Control thread: builds the converter for a stream's current format and channel layout.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The converter.</returns>
    internal static StreamRateConverter Create(RedirectedStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        int channels = (int)stream.Format.ChannelsPerFrame;
        if (channels is < 1 or > 8)
        {
            throw new RedirectionException($"A browser audio stream has {channels} channels; 1 to 8 are supported.");
        }

        FoldPlan plan = FoldGains(stream.ChannelLabels, channels);
        return new StreamRateConverter(stream, plan.Left, plan.Right) { UnknownLayout = plan.Unknown };
    }

    /// <summary>Provides the converter's next input frames: one Chromium pull, folded to stereo.</summary>
    /// <param name="requested">The frames the converter asks for.</param>
    /// <param name="input">Receives the folded stereo buffers.</param>
    /// <returns>The frames provided, at most <paramref name="requested"/>.</returns>
    internal int Provide(int requested, out RenderBufferList input)
    {
        // AudioConverter's input procedure, on the render thread: one Chromium pull, folded to stereo. A failed Chromium pull
        // is zero-filled by Fold; the converter still receives the frames it asked for.
        int frames = Math.Min(requested, MaximumFrames);
        _ = Fold(frames, _folded);
        input = _folded;
        return frames;
    }

    /// <summary>Render thread: produces the cycle's 48 kHz stereo frames into <see cref="Left"/> and <see cref="Right"/>.</summary>
    /// <param name="hostTime">The mixer cycle's host time, in host ticks, which is passed on to Chromium.</param>
    /// <param name="frames">The frames to produce.</param>
    /// <returns>Whether the frames were produced.</returns>
    [AllocationFree]
    internal bool Pull(ulong hostTime, int frames)
    {
        _hostTime = hostTime;
        if (_converter is null)
        {
            return Fold(frames, _output);
        }

        int status = ServiceLookup.Remembered<IAudioToolbox>().Convert(_converter.Converter, _output, frames, out int produced);
        if (status != 0 || produced < frames)
        {
            Left[produced..frames].Clear();
            Right[produced..frames].Clear();
        }

        return status == 0;
    }

    /// <summary>Control thread: forgets the converter's history so samples from before a stop are not replayed.</summary>
    internal void Reset()
    {
        if (_converter is not null)
        {
            ServiceLookup.Get<IAudioToolbox>().ResetConverter(_converter.Converter);
        }
    }

    private static FoldPlan FoldGains(uint[] labels, int channels)
    {
        var left = new float[channels];
        var right = new float[channels];
        if (channels == 1)
        {
            left[0] = right[0] = 1;
            return new FoldPlan(left, right, null);
        }

        bool understood = labels.Length == channels;
        for (int channel = 0; understood && channel < channels; channel++)
        {
            switch (labels[channel])
            {
                case 1 or 7: left[channel] = 1; break; // Left, LeftCenter
                case 2 or 8: right[channel] = 1; break; // Right, RightCenter
                case 3 or 9 or 42: left[channel] = right[channel] = Half; break; // Center, CenterSurround, Mono
                case 5 or 10 or 33: left[channel] = Half; break; // LeftSurround, LeftSurroundDirect, RearSurroundLeft
                case 6 or 11 or 34: right[channel] = Half; break; // RightSurround, RightSurroundDirect, RearSurroundRight
                case 4: break; // LFEScreen, dropped
                default: understood = false; break;
            }
        }

        if (understood || (channels == 2 && labels.Length == 0))
        {
            if (!understood)
            {
                left[0] = right[1] = 1;
            }

            return new FoldPlan(left, right, null);
        }

        Array.Clear(left);
        Array.Clear(right);
        left[0] = 1;
        right[1] = 1;
        return new FoldPlan(left, right, $"{channels} channels with labels [{string.Join(", ", labels)}]");
    }

    private bool Fold(int frames, RenderBufferList into)
    {
        // Calls Chromium's render callback for this stream's own frames, with a sample time in those frames.
        RenderBufferList source = _stream.Buffers;
        int channels = _leftGains.Length;
        int status = _stream.Callback is { } chromium
            ? ServiceLookup.Remembered<IAudioToolbox>().Render(chromium, new AudioCycleTime(_sampleTime, _hostTime), source, channels, frames)
            : -1;
        _sampleTime += frames;
        Span<float> left = into.Channel(0)[..frames];
        Span<float> right = into.Channel(1)[..frames];
        left.Clear();
        right.Clear();
        if (status != 0)
        {
            return false;
        }

        for (int channel = 0; channel < channels; channel++)
        {
            float l = _leftGains[channel];
            float r = _rightGains[channel];
            if (l == 0 && r == 0)
            {
                continue;
            }

            Span<float> samples = source.Channel(channel);
            for (int frame = 0; frame < frames; frame++)
            {
                left[frame] += samples[frame] * l;
                right[frame] += samples[frame] * r;
            }
        }

        return true;
    }

    /// <summary>How each channel contributes to left and right.</summary>
    /// <param name="Left">The left gain per channel.</param>
    /// <param name="Right">The right gain per channel.</param>
    /// <param name="Unknown">The layout, when it was not understood.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FoldPlan(float[] Left, float[] Right, string? Unknown);
}
