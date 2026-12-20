// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Proof;

/// <summary>
/// The macOS browser-audio redirection proof's probe: the browser-audio event log, a ring of the latest render cycles, each stream's
/// first and latest pulled and sounding cycles, and the timed control-thread events, written to the system log (Foundation
/// NSLog, through <see cref="IObjectiveCRuntime"/>) after CEF shutdown. The render-thread members make plain stores only.
/// A proof test registers it in place of the normal run's probe (<see cref="Registration.Register"/>) before the
/// desktop host is created.
/// </summary>
internal sealed class MacRedirectionProof : ICoreAudioProbe
{
    private const int MaximumLogLength = 64000;
    private const int CycleRingSize = 16384;
    private const int MaximumStreams = 64;
    private readonly Lock _gate = new();
    private readonly StringBuilder _log = new();
    private readonly long[] _cycleHost = new long[CycleRingSize];
    private readonly long[] _cycleCallback = new long[CycleRingSize];
    private readonly int[] _cycleFrames = new int[CycleRingSize];
    private readonly int[] _cycleStreams = new int[CycleRingSize];
    private readonly RedirectedStream?[] _streams = new RedirectedStream?[MaximumStreams];
    private readonly Pulls[] _pulls = Enumerable.Range(0, MaximumStreams).Select(_ => new Pulls()).ToArray();
    private long _cycleStarted = -1;
    private long _cycles;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacRedirectionProof"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacRedirectionProof()
    {
    }

    /// <inheritdoc />
    public void Note(string text)
    {
        lock (_gate)
        {
            if (_log.Length < MaximumLogLength)
            {
                _log.Append(text).Append("; ");
            }
        }
    }

    /// <inheritdoc />
    public void Count(string name, long amount) => Note(string.Create(CultureInfo.InvariantCulture, $"{name} +{amount}"));

    /// <inheritdoc />
    public void RecordCall(Handle stream, string name, string? detail) => Note(string.Create(CultureInfo.InvariantCulture, $"0x{Pointer(stream):x} {name}({detail})"));

    /// <inheritdoc />
    public void OwnHandle(Handle stream) => Note(string.Create(CultureInfo.InvariantCulture, $"own handle 0x{Pointer(stream):x}"));

    /// <inheritdoc />
    public void OnCycle(long hostNanoseconds, int frames, IMixerRender render)
    {
        long cycle = Interlocked.Increment(ref _cycles) - 1;
        int slot = (int)(cycle % CycleRingSize);
        _cycleCallback[slot] = ServiceLookup.Get<ICoreMedia>().HostNanoseconds();
        Interlocked.Exchange(ref _cycleStarted, cycle);
        _cycleHost[slot] = hostNanoseconds;
        _cycleFrames[slot] = frames;
        _cycleStreams[slot] = (render as MixerCore)?.RegisteredSources ?? 0;
    }

    /// <inheritdoc />
    [AllocationFree]
    public void OnPull(RedirectedStream stream, long cycle, ReadOnlySpan<float> first, ReadOnlySpan<float> second)
    {
        int index = Slot(stream, claim: true);
        if (index < 0)
        {
            return;
        }

        int firstSound = -1;
        int lastSound = -1;
        for (int frame = 0; frame < first.Length; frame++)
        {
            if (first[frame] != 0 || second[frame] != 0)
            {
                lastSound = frame;
                firstSound = firstSound < 0 ? frame : firstSound;
            }
        }

        Pulls pulls = _pulls[index];
        if (pulls.FirstPullCycle < 0)
        {
            pulls.FirstPullCycle = cycle;
        }

        pulls.LastPullCycle = cycle;
        if (lastSound >= 0)
        {
            if (pulls.FirstSoundCycle < 0)
            {
                pulls.FirstSoundCycle = cycle;
                pulls.FirstSoundFrame = firstSound;
            }

            pulls.LastSoundCycle = cycle;
            pulls.LastSoundFrameEnd = lastSound + 1;
        }
    }

    /// <inheritdoc />
    public void OnControl(string what, Handle unit, RedirectedStream? stream, IMixer? mixer)
    {
        // Host time, completed cycles and the cycle in progress, if any.
        long completed = mixer?.Cycles ?? -1;
        long started = Interlocked.Read(ref _cycleStarted);
        int index = stream is null ? -1 : Slot(stream, claim: false);
        string pulls = string.Empty;
        if (stream is not null)
        {
            Pulls value = index < 0 ? new Pulls() : _pulls[index];
            pulls = string.Create(CultureInfo.InvariantCulture, $" firstPull={value.FirstPullCycle} lastPull={value.LastPullCycle} firstSound={value.FirstSoundCycle}@{value.FirstSoundFrame} lastSound={value.LastSoundCycle}@{value.LastSoundFrameEnd}");
        }

        Note(string.Create(CultureInfo.InvariantCulture, $"DENICE-ICPT-EVENT {what} unit={unit} device={stream?.Device ?? 0} host={ServiceLookup.Get<ICoreMedia>().HostNanoseconds()} completedCycles={completed} cycleInProgress={(started >= completed ? started : -1)}{pulls}"));
    }

    /// <inheritdoc />
    public void Report(IMixer core)
    {
        ArgumentNullException.ThrowIfNull(core);
        var mixerCore = (MixerCore)core;
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        string mixer = string.Create(CultureInfo.InvariantCulture, $"cycles={mixerCore.Cycles}, last cycle frames={mixerCore.LastCycleFrames}, registered={mixerCore.RegisteredSources}, speech queued/mixed={mixerCore.SpeechFramesQueued}/{mixerCore.SpeechFramesMixed}, failure={mixerCore.Failure ?? "none"}");
        string events;
        lock (_gate)
        {
            events = _log.ToString();
        }

        runtime.Log($"DENICE audio proof after CefRuntime.Shutdown: {ServiceLookup.Get<AudioOutputRedirection>().Report}; speech: {ServiceLookup.Get<SpeechRedirection>().Report}; mixer: {mixer}; events: {events}");
        long completed = Interlocked.Read(ref _cycles);
        for (long cycle = Math.Max(0, completed - CycleRingSize); cycle < completed; cycle++)
        {
            int slot = (int)(cycle % CycleRingSize);
            runtime.Log(string.Create(CultureInfo.InvariantCulture, $"DENICE-ICPT-CYCLE {cycle} host={_cycleHost[slot]} callback={_cycleCallback[slot]} frames={_cycleFrames[slot]} streams={_cycleStreams[slot]}"));
        }
    }

    // The stream pointer, read back from the OS handle that names it; zero for a handle that holds none.
    private static nint Pointer(Handle stream) => stream.TryValue(out nint pointer) ? pointer : 0;

    // The stream's slot, found by reference without locks; with claim, a stream seen for the first time takes a free slot.
    private int Slot(RedirectedStream stream, bool claim)
    {
        for (int index = 0; index < MaximumStreams; index++)
        {
            RedirectedStream? held = Volatile.Read(ref _streams[index]);
            if (ReferenceEquals(held, stream))
            {
                return index;
            }

            if (held is null && claim && Interlocked.CompareExchange(ref _streams[index], stream, null) is null)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>A stream's first and latest pulled and sounding cycles, each -1 until seen; written only by the render thread.</summary>
    private sealed class Pulls
    {
        internal long FirstPullCycle { get; set; } = -1;

        internal long LastPullCycle { get; set; } = -1;

        internal long FirstSoundCycle { get; set; } = -1;

        internal long LastSoundCycle { get; set; } = -1;

        internal int FirstSoundFrame { get; set; } = -1;

        internal int LastSoundFrameEnd { get; set; } = -1;
    }
}
