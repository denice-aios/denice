// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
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
    private long _redirectionFailures;
    private Exception? _lastRedirectionFailure;
    private long _redirectionFailuresAtOnline = -1;
    private long _deviceFailuresSeen;
    private long _acceptedAtDeviceFailure;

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

    /// <summary>
    /// Gets every failure recorded at the browser audio redirection's site (<see cref="CallbackSites.Redirection"/>): a
    /// redirected stream refused, failed or stuck in Chromium's callback. Read from any thread, lock- and allocation-free.
    /// </summary>
    internal long RedirectionFailures => Interlocked.Read(ref _redirectionFailures);

    /// <inheritdoc />
    public bool RecordFailure(CallbackSite site, Exception failure)
    {
        if (ReferenceEquals(site, CallbackSites.MixerRender) && failure is not null)
        {
            // Any thread, real-time included: one compare-exchange of the given exception and one increment, nothing made.
            _ = Interlocked.CompareExchange(ref _firstOutputFailure, failure, null);
            _ = Interlocked.Increment(ref _outputFailures);
        }
        else if (ReferenceEquals(site, CallbackSites.Redirection) && failure is not null)
        {
            // The same on the redirection's site: the latest failure kept by reference, and one increment.
            Volatile.Write(ref _lastRedirectionFailure, failure);
            _ = Interlocked.Increment(ref _redirectionFailures);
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
            bool warming = warmUp is { Over: false };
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
                warmUp.LeadIn?.MixReturned(mixLeft, mixRight);
                warmUp.LeadIn?.MixInto(mixLeft, mixRight, cycleFrame);
                warmUp.Hit.MixInto(mixLeft, mixRight, cycleFrame);
            }

            // A cycle with no source, speech, host sound or warm-up still mixing (read before it mixed) is silence:
            // not queued, so the queue stays empty while CEF starts up or shutdown holds the main thread. It commits
            // the silence: all at a known sample-clock boundary, else only its start (the next may be stamped earlier).
            if (claims.Length > 0 || speech > 0 || sound > 0 || warming)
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
        Volatile.Read(ref _warmUp)?.LeadIn?.StreamLeft(removed);
    }

    /// <inheritdoc />
    public void QueueSpeech(float[] samples) => _speech.Enqueue(samples);

    /// <inheritdoc />
    public void HoldSpeech(bool held) => _speech.Hold(held);

    /// <inheritdoc />
    public void ClearSpeech() => _speech.Clear();

    /// <summary>
    /// Main thread, once, as the start goes online: the browser audio failures recorded so far are the start's, so only those
    /// recorded from now on can take Web Audio Down (<see cref="ReportAudioLoss"/>).
    /// </summary>
    internal void WatchFromOnline() => WatchRedirectionFrom(RedirectionFailures);

    /// <summary>
    /// Main thread: only browser audio failures recorded after <paramref name="failures"/> can take Web Audio Down from now on,
    /// as from a repair that succeeded with that count, so an earlier failure neither re-fails nor clears it.
    /// </summary>
    /// <param name="failures">The count of failures already accounted for.</param>
    internal void WatchRedirectionFrom(long failures) => Interlocked.Exchange(ref _redirectionFailuresAtOnline, failures);

    /// <summary>
    /// Main thread, on each pass of the run, each audio part on its own evidence: once Denice Audio is Up (from the start's
    /// commit on), reports it Down when the output has recorded a failure, a failed render, a lost device or a failed write,
    /// and Up again only once the output's device has accepted frames after the newest failure seen
    /// (<see cref="IMixerOutput.AcceptedFrames"/>); once Web Audio is Up, reports it Down when the browser audio redirection
    /// has recorded a failure since the start went online, and its repair reports it Up. A device failure never takes Web
    /// Audio Down, nor a browser one Denice Audio.
    /// </summary>
    internal void ReportAudioLoss()
    {
        IStatus status = ServiceLookup.Get<IStatus>();
        ReportDeviceOutput(status);
        long since = Interlocked.Read(ref _redirectionFailuresAtOnline);
        if (since >= 0 && RedirectionFailures > since && IsUp(status, IStatus.WebEngineAudio))
        {
            status.Report(IStatus.WebEngineAudio, PartState.Down, string.Create(CultureInfo.InvariantCulture, $"the browser audio redirection recorded {RedirectionFailures - since} failure(s) since the start went online, last: {Volatile.Read(ref _lastRedirectionFailure)?.Message}"));
        }
    }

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
    /// the one before, whose lead and hit are never heard again: its hit is dropped, and the streams registered before the
    /// new lead's own stay under the earlier lead's keep-out, so the earlier attempt's lead is never heard in this one. A
    /// warm-up with no lead, the hit alone, keeps every stream under the earlier lead's keep-out.
    /// </summary>
    /// <param name="leadIn">The attempt's browser lead-in, armed, or <see langword="null"/> for a start going on without the page's Web Audio.</param>
    /// <param name="hit">The attempt's cue hit, armed.</param>
    internal void BeginWarmUp(BrowserLeadIn? leadIn, CueHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        WarmUp? earlier = Volatile.Read(ref _warmUp);
        Volatile.Write(ref _warmUp, new WarmUp(leadIn, hit) { Retiring = earlier?.LeadIn ?? earlier?.Retiring });
    }

    /// <summary>
    /// Gets the frame of the mixer's own sample sequence that a moment on the host clock falls at, from the newest cycle's
    /// place: what the warm-up is planned on, so the lead and the hit are placed in the frames the mixer renders.
    /// </summary>
    /// <param name="hostNanoseconds">The moment, in host nanoseconds.</param>
    /// <returns>The frame.</returns>
    internal long FrameAt(long hostNanoseconds) => MixerClock.Frame(hostNanoseconds) + Volatile.Read(ref _frameOffset);

    /// <summary>
    /// Counts the sources registered now whose registration's place is <paramref name="sequence"/> or later (from
    /// <see cref="NextRegistration"/>): those that joined since then and are still in the mixer, never one that left.
    /// </summary>
    /// <param name="sequence">The first registration's place counted.</param>
    /// <returns>The count.</returns>
    internal int RegisteredSince(long sequence) => Volatile.Read(ref _claims).Count(claim => claim.Sequence >= sequence);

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

    private static bool IsUp(IStatus status, string part) => status.Read(part) is { State: MachineFactState.Known, Value: PartState.Up };

    private static bool IsDown(IStatus status, string part) => status.Read(part) is { State: MachineFactState.Known, Value: PartState.Down };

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

    // Main thread. Each failure seen starts a fresh baseline: the failure count is read before the device's accepted frames,
    // so every frame accepted before that failure is already in the baseline and none of them can clear it. Denice Audio
    // comes Up again only when the device has accepted frames since, with no newer failure recorded before or after reading
    // them; a rendered cycle, or a device reopened, is not accepted output. The start's own step accounts for any failure
    // before the start commits, so nothing is read before Denice Audio is first reported.
    private void ReportDeviceOutput(IStatus status)
    {
        long failures = OutputFailures;
        if (IsUp(status, IStatus.DeniceAudio))
        {
            if (failures > _deviceFailuresSeen)
            {
                _deviceFailuresSeen = failures;
                _acceptedAtDeviceFailure = ServiceLookup.Get<IMixerOutput>().AcceptedFrames;
                status.Report(IStatus.DeniceAudio, PartState.Down, string.Create(CultureInfo.InvariantCulture, $"the mixer's output recorded {failures} failure(s), first: {OutputFailure}"));
            }

            return;
        }

        if (_deviceFailuresSeen == 0 || !IsDown(status, IStatus.DeniceAudio))
        {
            return;
        }

        long accepted = ServiceLookup.Get<IMixerOutput>().AcceptedFrames;
        if (failures > _deviceFailuresSeen)
        {
            // Another failure while it is Down: the baseline moves to it.
            _deviceFailuresSeen = failures;
            _acceptedAtDeviceFailure = accepted;
        }
        else if (accepted > _acceptedAtDeviceFailure && OutputFailures == failures)
        {
            status.Report(IStatus.DeniceAudio, PartState.Up, string.Create(CultureInfo.InvariantCulture, $"the output's device accepted {accepted - _acceptedAtDeviceFailure} frame(s) after its latest failure, {failures} failure(s) recorded in all"));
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
        if (warmUp.Retiring is { } earlier && (warmUp.LeadIn is null || claim.Sequence < warmUp.LeadIn.EligibleFrom))
        {
            earlier.Take(claim, sourceLeft, sourceRight, cycleFrame);
        }

        warmUp.LeadIn?.Take(claim, sourceLeft, sourceRight, cycleFrame);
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
                _ = RecordFailure(CallbackSites.Redirection, new RedirectionException("A browser audio stream's Chromium callback ran for more than two seconds while the stream was being stopped; its removal waits for it to return."));
            }

            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>One attempt's warm-up in the mixer: its browser lead-in, if any, and its cue hit.</summary>
    /// <param name="LeadIn">The browser lead-in, or <see langword="null"/> for the hit alone.</param>
    /// <param name="Hit">The cue hit.</param>
    private sealed record WarmUp(BrowserLeadIn? LeadIn, CueHit Hit)
    {
        private long? _offset;

        /// <summary>Gets the warm-up's lead this one replaced, which keeps the streams registered before this lead's out of the mix.</summary>
        internal BrowserLeadIn? Retiring { get; init; }

        /// <summary>
        /// Gets a value indicating whether the warm-up has nothing left to mix: its hit is over and its lead, if any,
        /// finished. The warm-up itself stays, so any stream still in the mix keeps every protection it gives; render
        /// thread.
        /// </summary>
        internal bool Over => Hit.Done && (LeadIn?.Finished ?? true);

        // PulseAudio's continuous sample clock can have fallen behind the host while the browser was opening.
        // Align it once when the plan reaches the render thread. Later bunched callbacks still play consecutive samples.
        internal long HostOffset(long host, long capture) =>
            _offset ??= MixerClock.Frame(host) - MixerClock.Frame(capture);
    }
}
