// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Browser;

namespace Denice.Desktop.Audio;

/// <summary>
/// The OS-agnostic browser mixer. Each render cycle of the mixer's own output sums every registered redirected source,
/// queued page speech and the host's own queued sounds at unity gain into 48 kHz stereo, and queues the same samples for
/// the browser's audio sink, which receives them on the main thread, so playback and recording carry identical audio.
/// </summary>
internal sealed class MixerCore : IMixer
{
    /// <summary>The mixer's sample rate (<see cref="IMixer.SampleRate"/>).</summary>
    internal const int SampleRate = IMixer.SampleRate;

    /// <summary>The most frames one cycle mixes (<see cref="IMixer.MaximumCycleFrames"/>).</summary>
    internal const int MaximumCycleFrames = IMixer.MaximumCycleFrames;

    private const int OutputChannels = 2;

    // Mixed blocks the main thread had no room for are the recording's loss, not the output's: recorded at their own site,
    // so they fail the recording and are never counted as an output failure.
    private static readonly CallbackSite MixedQueue = CallbackSite.Create(nameof(MixedQueue), typeof(AudioDeviceException));
    private readonly Lock _gate = new();
    private readonly AudioBlockQueue _mixed = new(SampleRate * 2 * OutputChannels, 1024);
    private readonly SpeechQueue _speech = new();
    private readonly HostSoundQueue _sounds = new();
    private readonly float[] _drainPlanar = new float[MaximumCycleFrames * OutputChannels];
    private readonly float[] _sourceLeft = new float[MaximumCycleFrames];
    private readonly float[] _sourceRight = new float[MaximumCycleFrames];
    private MixerClaim[] _claims = [];
    private long _registrations;
    private WarmUp? _warmUp;
    private long _cycles;
    private long _nextFrame = long.MinValue;
    private long _frameOffset;
    private int _reanchors;
    private long _largestDrift;
    private long _hostOffset = long.MinValue;
    private long _largestHostJump;
    private long _nextPlacementFrame = long.MinValue;
    private long _largestPlacementGap;
    private bool _sinkStarted;
    private bool _failureReported;
    private long _droppedReported;
    private long _silentThrough;
    private long _silenceReported;
    private long _outputFailures;
    private Exception? _firstOutputFailure;

    /// <summary>
    /// Initializes a new instance of the <see cref="MixerCore"/> class: the process's one mixer, made only in the assembly's
    /// Register method.
    /// </summary>
    internal MixerCore()
    {
    }

    /// <inheritdoc />
    public CallbackFailures Failures { get; } = new();

    /// <inheritdoc />
    public long Cycles => Interlocked.Read(ref _cycles);

    /// <inheritdoc />
    public Action? MainThreadTick { get; set; }

    /// <inheritdoc />
    public long SpeechFramesQueued => _speech.Queued;

    /// <inheritdoc />
    public long SpeechFramesDone => _speech.Done;

    /// <summary>Gets the speech frames mixed into the output so far.</summary>
    internal long SpeechFramesMixed => _speech.Mixed;

    /// <summary>Gets the host sound frames mixed into the output so far.</summary>
    internal long HostSoundFramesMixed => _sounds.Mixed;

    /// <summary>Gets a value indicating whether every host sound queued so far has been mixed to its end.</summary>
    internal bool HostSoundsPlayed => _sounds.Mixed >= _sounds.Queued && Volatile.Read(ref _warmUp) is not { Hit.Done: false };

    /// <summary>Gets the number of sources currently registered.</summary>
    internal int RegisteredSources => Volatile.Read(ref _claims).Length;

    /// <summary>Gets the first audio failure, from the render thread, a redirected stream or a bounded wait, if any.</summary>
    internal string? Failure => Failures.First?.Message;

    /// <summary>Gets the frames per device cycle seen most recently.</summary>
    internal int LastCycleFrames { get; private set; }

    /// <summary>
    /// Gets how many times a cycle's host moment was a whole cycle or more from where the mixer's sample sequence had
    /// reached, so the sequence was placed again there.
    /// </summary>
    internal int Reanchors => Volatile.Read(ref _reanchors);

    /// <summary>Gets the largest distance, in frames, of any cycle's host moment from the place the sequence gave it.</summary>
    internal long LargestDrift => Interlocked.Read(ref _largestDrift);

    /// <summary>
    /// Gets the largest change, in frames, between one cycle and the next of how far its host time is from its placement:
    /// how far the host stamps jumped against the output's own sample sequence.
    /// </summary>
    internal long LargestHostJump => Interlocked.Read(ref _largestHostJump);

    /// <summary>
    /// Gets the largest gap, in frames, between where a cycle's placement is and where the cycle before it ended on the
    /// placement timeline: the largest skip (positive) or repeat (negative) of the output's own sample sequence.
    /// </summary>
    internal long LargestPlacementGap => Interlocked.Read(ref _largestPlacementGap);

    /// <summary>
    /// Gets how many output failures were recorded since the mixer was made: a failed render, a lost output device or a
    /// failed output write, each at the MixerRender site through <see cref="RecordFailure"/>. Every one is counted, whichever
    /// failure the shared record kept first. Read from any thread, lock- and allocation-free.
    /// </summary>
    internal long OutputFailures => Interlocked.Read(ref _outputFailures);

    /// <summary>Gets the first output failure's message, or <see langword="null"/> while none was recorded.</summary>
    internal string? OutputFailure => Volatile.Read(ref _firstOutputFailure)?.Message;

    /// <inheritdoc />
    public bool RecordFailure(CallbackSite site, Exception failure)
    {
        if (ReferenceEquals(site, CallbackSites.MixerRender) && failure is not null)
        {
            // Any thread, real-time included: one compare-exchange of the given exception and one increment, nothing made.
            _ = Interlocked.CompareExchange(ref _firstOutputFailure, failure, null);
            _ = Interlocked.Increment(ref _outputFailures);
        }

        return Failures.Record(site, failure!);
    }

    /// <inheritdoc />
    public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds) =>
        RenderCycle(left, right, hostNanoseconds, hostNanoseconds, hostNanoseconds);

    /// <inheritdoc />
    public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds, long captureNanoseconds, long silentThroughNanoseconds, long? placementNanoseconds = null)
    {
        // Real-time thread: no locks, no allocation; sources are read from an immutable snapshot.
        long cycle = Interlocked.Read(ref _cycles);
        try
        {
            int frames = Math.Min(left.Length, right.Length);
            LastCycleFrames = frames;
            left.Clear();
            right.Clear();
            int count = Math.Min(frames, MaximumCycleFrames);
            Span<float> mixLeft = left[..count];
            Span<float> mixRight = right[..count];
            MixerClaim[] claims = Volatile.Read(ref _claims);
            WarmUp? warmUp = Volatile.Read(ref _warmUp);
            long placement = placementNanoseconds ?? captureNanoseconds;
            NoteJumps(hostNanoseconds, placement, frames);
            long cycleFrame = PlaceCycle(placement, frames) + (warmUp?.HostOffset(hostNanoseconds, placement) ?? 0);
            foreach (MixerClaim claim in claims)
            {
                if (warmUp is null)
                {
                    MixSource(claim, mixLeft, mixRight, hostNanoseconds, cycle);
                }
                else
                {
                    MixDuringWarmUp(warmUp, claim, mixLeft, mixRight, hostNanoseconds, cycle, cycleFrame);
                }
            }

            int speech = _speech.MixInto(mixLeft, mixRight);
            int sound = _sounds.MixInto(mixLeft, mixRight, hostNanoseconds);
            if (warmUp is not null)
            {
                warmUp.LeadIn.MixReturned(mixLeft, mixRight);
                warmUp.LeadIn.MixInto(mixLeft, mixRight, cycleFrame);
                warmUp.Hit.MixInto(mixLeft, mixRight, cycleFrame);
            }

            // A cycle with no source, no speech and no host sound is silence: it is not queued, which keeps the queue empty
            // while CEF starts up and the main thread cannot drain it. A known sample-clock boundary can commit the
            // whole silent cycle. Without one, only its start is safe: the next cycle can be timestamped before its
            // predecessor's inferred end, and committing silence that far could cut off its first sound.
            if (claims.Length > 0 || speech > 0 || sound > 0 || warmUp is not null)
            {
                _ = _mixed.TryWrite(mixLeft, mixRight, captureNanoseconds);
            }
            else
            {
                Volatile.Write(ref _silentThrough, silentThroughNanoseconds);
            }
        }
        catch (Exception error) when (RecordFailure(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread: a managed exception must not cross the device's render callback.
        }
        finally
        {
            Interlocked.Increment(ref _cycles);
        }
    }

    /// <inheritdoc />
    public IMixerClaim Register(IMixerSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            MixerClaim? existing = Array.Find(_claims, claim => ReferenceEquals(claim.Source, source));
            if (existing is not null)
            {
                return existing;
            }

            var added = new MixerClaim(source, ++_registrations);
            Volatile.Write(ref _claims, [.. _claims, added]);
            return added;
        }
    }

    /// <inheritdoc />
    public void Unregister(IMixerSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        MixerClaim? removed;
        lock (_gate)
        {
            removed = Array.Find(_claims, claim => ReferenceEquals(claim.Source, source));
            if (removed is not null)
            {
                Volatile.Write(ref _claims, [.. _claims.Where(claim => !ReferenceEquals(claim, removed))]);
            }
        }

        if (removed is null)
        {
            return;
        }

        removed.MarkRemoved();
        WaitWhileInCallback(removed);
        Volatile.Read(ref _warmUp)?.LeadIn.StreamLeft(removed);
    }

    /// <inheritdoc />
    public void QueueSpeech(float[] samples) => _speech.Enqueue(samples);

    /// <inheritdoc />
    public void HoldSpeech(bool held) => _speech.Hold(held);

    /// <inheritdoc />
    public void ClearSpeech() => _speech.Clear();

    /// <summary>
    /// Queues one of the host's own sounds to start at the sample of its planned moment, whatever else the run is doing
    /// then, after any queued before it.
    /// </summary>
    /// <param name="sound">The sound, at the mixer rate.</param>
    /// <param name="atNanoseconds">The moment its first frame plays, on the host clock the cycles are stamped with.</param>
    internal void PlaySound(HostSound sound, long atNanoseconds) => _sounds.Enqueue(sound, atNanoseconds);

    /// <summary>
    /// Begins the start's warm-up in the mixer: from the next cycle the page's lead is taken from the browser stream that
    /// carries it and heard at its planned frame, and the cue's hit waits for the start's final boundary. Replacing it ends
    /// the one before, whose lead and hit are never heard again.
    /// </summary>
    /// <param name="leadIn">The attempt's browser lead-in, armed.</param>
    /// <param name="hit">The attempt's cue hit, armed.</param>
    internal void BeginWarmUp(BrowserLeadIn leadIn, CueHit hit)
    {
        ArgumentNullException.ThrowIfNull(leadIn);
        ArgumentNullException.ThrowIfNull(hit);
        Volatile.Write(ref _warmUp, new WarmUp(leadIn, hit));
    }

    /// <summary>
    /// Gets the frame of the mixer's own sample sequence that a moment on the host clock falls at, from the newest cycle's
    /// place: what the warm-up is planned on, so the lead and the hit are placed in the frames the mixer renders.
    /// </summary>
    /// <param name="hostNanoseconds">The moment, in host nanoseconds.</param>
    /// <returns>The frame.</returns>
    internal long FrameAt(long hostNanoseconds) => MixerClock.Frame(hostNanoseconds) + Volatile.Read(ref _frameOffset);

    /// <summary>Gets the next registration's place: a stream registered from now on has at least this one.</summary>
    /// <returns>The sequence.</returns>
    internal long NextRegistration()
    {
        lock (_gate)
        {
            return _registrations + 1;
        }
    }

    /// <summary>Hands mixed blocks, then the end of any later silence, and any first failure, to the sink on the main thread.</summary>
    /// <param name="sink">The browser's audio sink.</param>
    internal void DrainTo(IPlatformBrowserAudioSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);

        // The silence's end is read before the queue is drained: a packet produced before it was queued before it was
        // written, so it is drained below and the silence never runs past audio not yet handed over.
        long silentThrough = Volatile.Read(ref _silentThrough);
        while (_mixed.TryRead(_drainPlanar, out int channels, out int frames, out long host))
        {
            if (!_sinkStarted)
            {
                sink.OnAudioStarted(OutputChannels, SampleRate);
                _sinkStarted = true;
            }

            // The block is planar, as the sink reads it: the left channel's frames, then the right channel's.
            sink.OnAudioPacket(_drainPlanar.AsSpan(0, frames * channels), frames, host / 1_000_000);
        }

        if (silentThrough > _silenceReported)
        {
            _silenceReported = silentThrough;
            sink.OnAudioSilentThrough(silentThrough / 1_000_000);
        }

        long dropped = _mixed.Dropped;
        if (dropped != _droppedReported)
        {
            _droppedReported = dropped;
            _ = Failures.Record(MixedQueue, new AudioDeviceException($"{dropped} mixed audio blocks were dropped because the main thread fell behind."));
        }

        if (!_failureReported && Failure is { } failure)
        {
            _failureReported = true;
            sink.OnAudioError(failure);
        }

        MainThreadTick?.Invoke();
    }

    private static void MixSource(MixerClaim claim, Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (!claim.TryEnter())
        {
            // Removed after this cycle read its snapshot: the browser may already have freed what the source reads.
            return;
        }

        try
        {
            claim.Source.MixInto(left, right, hostNanoseconds, cycle);
        }
        finally
        {
            claim.Exit();
        }
    }

    /// <summary>
    /// Places a cycle in the mixer's own sample sequence: right after the cycle before it, since the mixer renders every frame
    /// once and in order, so a cycle's host moment, stamped and rounded on its own, never makes frames look skipped or
    /// repeated. Only a cycle whose host moment is a whole cycle or more from where the sequence reached (the output
    /// stalled, skipped or started again) is placed at its host moment, which is a real discontinuity.
    /// </summary>
    private long PlaceCycle(long hostNanoseconds, int frames)
    {
        long hostFrame = MixerClock.Frame(hostNanoseconds);
        long cycleFrame = _nextFrame;
        long drift = cycleFrame == long.MinValue ? 0 : Math.Abs(hostFrame - cycleFrame);
        if (cycleFrame == long.MinValue || frames <= 0 || drift >= frames)
        {
            if (cycleFrame != long.MinValue)
            {
                _ = Interlocked.Increment(ref _reanchors);
            }

            cycleFrame = hostFrame;
        }
        else if (drift > _largestDrift)
        {
            Interlocked.Exchange(ref _largestDrift, drift);
        }

        _nextFrame = cycleFrame + frames;
        Volatile.Write(ref _frameOffset, cycleFrame - hostFrame);
        return cycleFrame;
    }

    // How far the host stamps and the placement moved apart from one cycle to the next, and how far the placement skipped:
    // numbers a failed start reports, never used to place anything.
    private void NoteJumps(long hostNanoseconds, long placementNanoseconds, int frames)
    {
        long placementFrame = MixerClock.Frame(placementNanoseconds);
        long offset = MixerClock.Frame(hostNanoseconds) - placementFrame;
        if (_hostOffset != long.MinValue && Math.Abs(offset - _hostOffset) > _largestHostJump)
        {
            Interlocked.Exchange(ref _largestHostJump, Math.Abs(offset - _hostOffset));
        }

        if (_nextPlacementFrame != long.MinValue && Math.Abs(placementFrame - _nextPlacementFrame) > Math.Abs(_largestPlacementGap))
        {
            Interlocked.Exchange(ref _largestPlacementGap, placementFrame - _nextPlacementFrame);
        }

        _hostOffset = offset;
        _nextPlacementFrame = placementFrame + frames;
    }

    /// <summary>
    /// During the warm-up each source is mixed alone first, so the page's lead can be taken out of its own stream before it
    /// reaches the mix; every other source, and the rest of that one, is added unchanged.
    /// </summary>
    private void MixDuringWarmUp(WarmUp warmUp, MixerClaim claim, Span<float> mixLeft, Span<float> mixRight, long hostNanoseconds, long cycle, long cycleFrame)
    {
        int count = mixLeft.Length;
        Span<float> sourceLeft = _sourceLeft.AsSpan(0, count);
        Span<float> sourceRight = _sourceRight.AsSpan(0, count);
        sourceLeft.Clear();
        sourceRight.Clear();
        MixSource(claim, sourceLeft, sourceRight, hostNanoseconds, cycle);
        warmUp.LeadIn.Take(claim, sourceLeft, sourceRight, cycleFrame);
        for (int frame = 0; frame < count; frame++)
        {
            mixLeft[frame] += sourceLeft[frame];
            mixRight[frame] += sourceRight[frame];
        }
    }

    private void WaitWhileInCallback(MixerClaim claim)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        bool reported = false;
        while (claim.InCallback)
        {
            if (!reported && clock.GetElapsedTime(started) > TimeSpan.FromSeconds(2))
            {
                reported = true;
                _ = Failures.Record(CallbackSites.Redirection, new RedirectionException("A browser audio stream's Chromium callback ran for more than two seconds while the stream was being stopped; its removal waits for it to return."));
            }

            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>One attempt's warm-up in the mixer: its browser lead-in and its cue hit.</summary>
    /// <param name="LeadIn">The browser lead-in.</param>
    /// <param name="Hit">The cue hit.</param>
    private sealed record WarmUp(BrowserLeadIn LeadIn, CueHit Hit)
    {
        private long? _offset;

        // PulseAudio's continuous sample clock can have fallen behind the host while the browser was opening.
        // Align it once when the plan reaches the render thread. Later bunched callbacks still play consecutive samples.
        internal long HostOffset(long host, long capture) =>
            _offset ??= MixerClock.Frame(host) - MixerClock.Frame(capture);
    }
}
