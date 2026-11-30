// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Diagnostics;

/// <summary>
/// The macOS browser-audio diagnostics probe: the browser-audio event log, a ring of the latest render cycles, each stream's
/// first and latest pulled and sounding cycles, and the timed control-thread events, written to the system log (Foundation
/// NSLog, through <see cref="IObjectiveCRuntime"/>) after CEF shutdown. The render-thread members make plain stores only.
/// A run that wants it calls <see cref="Install"/> before it creates the desktop host.
/// </summary>
internal sealed class CoreAudioDiagnostics : ICoreAudioProbe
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

    /// <summary>Initializes a new instance of the <see cref="CoreAudioDiagnostics"/> class.</summary>
    internal CoreAudioDiagnostics()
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
    public void Call(nint handle, string call, string? detail) => Note(string.Create(CultureInfo.InvariantCulture, $"0x{handle:x} {call}({detail})"));

    /// <inheritdoc />
    public void OwnHandle(nint handle) => Note(string.Create(CultureInfo.InvariantCulture, $"own handle 0x{handle:x}"));

    /// <inheritdoc />
    public void OnCycle(long hostNanoseconds, int frames, IMixerRender render)
    {
        long cycle = Interlocked.Increment(ref _cycles) - 1;
        int slot = (int)(cycle % CycleRingSize);
        _cycleCallback[slot] = CoreMedia.Shared.HostNanoseconds();
        Interlocked.Exchange(ref _cycleStarted, cycle);
        _cycleHost[slot] = hostNanoseconds;
        _cycleFrames[slot] = frames;
        _cycleStreams[slot] = (render as MixerCore)?.RegisteredSources ?? 0;
    }

    /// <inheritdoc />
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
    public void OnControl(string what, nint unit, RedirectedStream? stream, MixerCore? mixer)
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

        Note(string.Create(CultureInfo.InvariantCulture, $"DENICE-ICPT-EVENT {what} unit=0x{unit:x} device={stream?.Device ?? 0} host={CoreMedia.Shared.HostNanoseconds()} completedCycles={completed} cycleInProgress={(started >= completed ? started : -1)}{pulls}"));
    }

    /// <inheritdoc />
    public void Report(MixerCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        IObjectiveCRuntime runtime = ObjectiveCRuntime.Shared;
        string mixer = string.Create(CultureInfo.InvariantCulture, $"cycles={core.Cycles}, last cycle frames={core.LastCycleFrames}, registered={core.RegisteredSources}, speech queued/mixed={core.SpeechFramesQueued}/{core.SpeechFramesMixed}, failure={core.Failure ?? "none"}");
        string events;
        lock (_gate)
        {
            events = _log.ToString();
        }

        runtime.Log($"DENICE audio diagnostics after CefRuntime.Shutdown: {AudioOutputRedirection.Report}; speech: {SpeechRedirection.Report}; mixer: {mixer}; events: {events}");
        long completed = Interlocked.Read(ref _cycles);
        for (long cycle = Math.Max(0, completed - CycleRingSize); cycle < completed; cycle++)
        {
            int slot = (int)(cycle % CycleRingSize);
            runtime.Log(string.Create(CultureInfo.InvariantCulture, $"DENICE-ICPT-CYCLE {cycle} host={_cycleHost[slot]} callback={_cycleCallback[slot]} frames={_cycleFrames[slot]} streams={_cycleStreams[slot]}"));
        }
    }

    /// <summary>Installs a new probe as the browser audio's diagnostics and trace probe, for the rest of the process.</summary>
    /// <returns>The installed probe.</returns>
    internal static CoreAudioDiagnostics Install()
    {
        var probe = new CoreAudioDiagnostics();
        MacAudioDiagnostics.Use(probe);
        return probe;
    }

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
