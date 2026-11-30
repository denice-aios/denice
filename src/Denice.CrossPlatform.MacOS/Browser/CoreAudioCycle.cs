// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The Core Audio render cycle in progress: its AudioTimeStamp, which Chromium's render callbacks and AudioConverter
/// receive. Written by the render thread before each cycle, read by the redirected streams during it.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Audio interop: render callbacks exchange stable unmanaged buffers with AudioToolbox and Chromium.")]
internal sealed unsafe class CoreAudioCycle
{
#if DENICE_AUDIO_DIAGNOSTICS
    private const int CycleRingSize = 16384;
    private readonly long[] _cycleHost = new long[CycleRingSize];
    private readonly long[] _cycleCallback = new long[CycleRingSize];
    private readonly int[] _cycleFrames = new int[CycleRingSize];
    private readonly int[] _cycleStreams = new int[CycleRingSize];
    private long _cycleStarted = -1;
    private long _cycles;

    /// <summary>Gets the index of the cycle that has started most recently, or -1.</summary>
    internal long CycleStarted => Interlocked.Read(ref _cycleStarted);
#endif

    /// <summary>Gets the AudioTimeStamp of the cycle in progress.</summary>
    internal nint Timestamp { get; private set; }

    /// <summary>Runs one Core Audio render cycle into a two-buffer non-interleaved list.</summary>
    /// <param name="render">The mixer render.</param>
    /// <param name="timestamp">The cycle's AudioTimeStamp.</param>
    /// <param name="frames">The frames requested.</param>
    /// <param name="bufferList">The output AudioBufferList with two float buffers.</param>
    internal void Render(IMixerRender render, nint timestamp, int frames, nint bufferList)
    {
        Timestamp = timestamp;
        float* left = (float*)Marshal.ReadIntPtr(bufferList + 8 + 8);
        float* right = (float*)Marshal.ReadIntPtr(bufferList + 8 + 16 + 8);
        long host = CoreMedia.Shared.HostTimeToNanoseconds(*(ulong*)(timestamp + 8));
#if DENICE_AUDIO_DIAGNOSTICS
        long cycle = Interlocked.Increment(ref _cycles) - 1;
        int slot = (int)(cycle % CycleRingSize);
        _cycleCallback[slot] = CoreMedia.Shared.HostNanoseconds();
        Interlocked.Exchange(ref _cycleStarted, cycle);
        _cycleHost[slot] = host;
        _cycleFrames[slot] = frames;
        _cycleStreams[slot] = (render as MixerCore)?.RegisteredSources ?? 0;
#endif
        render.RenderCycle(new Span<float>(left, frames), new Span<float>(right, frames), host);
    }

#if DENICE_AUDIO_DIAGNOSTICS
    /// <summary>Formats the recorded cycles in a range; called off the render thread.</summary>
    /// <param name="first">The first cycle index.</param>
    /// <param name="last">The last cycle index.</param>
    /// <returns>One line per cycle still held in the ring.</returns>
    internal IEnumerable<string> DescribeCycles(long first, long last)
    {
        long completed = Interlocked.Read(ref _cycles);
        for (long cycle = Math.Max(0, Math.Max(first, completed - CycleRingSize)); cycle <= Math.Min(last, completed - 1); cycle++)
        {
            int slot = (int)(cycle % CycleRingSize);
            yield return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"DENICE-ICPT-CYCLE {cycle} host={_cycleHost[slot]} callback={_cycleCallback[slot]} frames={_cycleFrames[slot]} streams={_cycleStreams[slot]}");
        }
    }
#endif
}
