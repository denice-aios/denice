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
internal sealed class MixerCore : IMixerRender
{
    /// <summary>The mixer's sample rate.</summary>
    internal const int SampleRate = 48000;

    /// <summary>The most frames one cycle mixes; a longer cycle is cleared beyond this and left silent there.</summary>
    internal const int MaximumCycleFrames = 4096;

    private const int OutputChannels = 2;
    private readonly Lock _gate = new();
    private readonly MixedAudioQueue _mixed = new(SampleRate * 2, 1024);
    private readonly SpeechQueue _speech = new();
    private readonly HostSoundQueue _sounds = new();
    private readonly float[] _drainLeft = new float[MaximumCycleFrames];
    private readonly float[] _drainRight = new float[MaximumCycleFrames];
    private readonly float[] _drainPlanar = new float[MaximumCycleFrames * OutputChannels];
    private MixerClaim[] _claims = [];
    private long _cycles;
    private bool _sinkStarted;
    private bool _failureReported;
    private long _droppedReported;
    private long _silentThrough;
    private long _silenceReported;
    internal static readonly long[] ProbeHost = new long[64];
    internal static readonly long[] ProbeNow = new long[64];
    internal static readonly int[] ProbeFrames = new int[64];
    internal static int ProbeCount;
    internal static float ProbePrevious;

    internal static void ProbeDump(long originTimestamp)
    {
        long originNs = Denice.Desktop.Recording.FrameClock.Nanoseconds(originTimestamp);
        for (int index = 0; index < ProbeCount; index++)
        {
            System.Console.Error.WriteLine($"PROBE mixer onset cycle host {(ProbeHost[index] - originNs) / 1e6:F1} ms, rendered at {(Denice.Desktop.Recording.FrameClock.Nanoseconds(ProbeNow[index]) - originNs) / 1e6:F1} ms, frames {ProbeFrames[index]}");
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MixerCore"/> class: the process's one mixer, made only in the assembly's
    /// Register method.
    /// </summary>
    internal MixerCore()
    {
    }

    /// <inheritdoc />
    public CallbackFailures Failures { get; } = new();

    /// <summary>Gets the number of completed render cycles.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets every speech frame ever queued; an utterance's position starts here.</summary>
    internal long SpeechFramesQueued => _speech.Queued;

    /// <summary>Gets every queued speech frame that has been mixed or discarded.</summary>
    internal long SpeechFramesDone => _speech.Done;

    /// <summary>Gets the speech frames mixed into the output so far.</summary>
    internal long SpeechFramesMixed => _speech.Mixed;

    /// <summary>Gets the host sound frames mixed into the output so far.</summary>
    internal long HostSoundFramesMixed => _sounds.Mixed;

    /// <summary>Gets a value indicating whether every host sound queued so far has been mixed to its end.</summary>
    internal bool HostSoundsPlayed => _sounds.Mixed >= _sounds.Queued;

    /// <summary>Gets or sets the work run on the main thread each time mixed audio is drained (speech events).</summary>
    internal Action? MainThreadTick { get; set; }

    /// <summary>Gets the number of sources currently registered.</summary>
    internal int RegisteredSources => Volatile.Read(ref _claims).Length;

    /// <summary>Gets the first audio failure, from the render thread, a redirected stream or a bounded wait, if any.</summary>
    internal string? Failure => Failures.First?.Message;

    /// <summary>Gets the frames per device cycle seen most recently.</summary>
    internal int LastCycleFrames { get; private set; }

    /// <inheritdoc />
    public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds)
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
            if (claims.Length > 0)
            {
                IRedirectedSource mixing = ServiceLookup.Get<IRedirectedSource>();
                foreach (MixerClaim claim in claims)
                {
                    MixSource(mixing, claim, mixLeft, mixRight, hostNanoseconds, cycle);
                }
            }

            int speech = _speech.MixInto(mixLeft, mixRight);
            int sound = _sounds.MixInto(mixLeft, mixRight, hostNanoseconds);

            // A cycle with no source, no speech and no host sound is silence: it is not queued, which keeps the queue empty
            // while CEF starts up and the main thread cannot drain it. Only its start is kept, so the recording's audio can be
            // silence to there (DrainTo); an encoder that interleaves its tracks holds the video back while audio stops. Not
            // its end: an output that renders cycles back to back (libpulse's write requests) stamps the next cycle before
            // this one's end, and silence past that would cut the start of the sound that follows.
            float probePeak = 0;
            foreach (float value in mixLeft)
            {
                probePeak = Math.Max(probePeak, Math.Abs(value));
            }

            if (probePeak > 0.2f && ProbePrevious < 0.02f && ProbeCount < ProbeHost.Length)
            {
                ProbeHost[ProbeCount] = hostNanoseconds;
                ProbeNow[ProbeCount] = System.Diagnostics.Stopwatch.GetTimestamp();
                ProbeFrames[ProbeCount] = frames;
                ProbeCount++;
            }

            ProbePrevious = probePeak;
            if (claims.Length > 0 || speech > 0 || sound > 0)
            {
                _ = _mixed.TryWrite(mixLeft, mixRight, hostNanoseconds);
            }
            else
            {
                Volatile.Write(ref _silentThrough, hostNanoseconds);
            }
        }
        catch (Exception error) when (Failures.Record(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread: a managed exception must not cross the device's render callback.
        }
        finally
        {
            Interlocked.Increment(ref _cycles);
        }
    }

    /// <summary>Adds a source to the snapshot the render thread reads; registering a registered source changes nothing.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The source's registration.</returns>
    internal MixerClaim Register(MixerSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            MixerClaim? existing = Array.Find(_claims, claim => ReferenceEquals(claim.Source, source));
            if (existing is not null)
            {
                return existing;
            }

            var added = new MixerClaim(source);
            Volatile.Write(ref _claims, [.. _claims, added]);
            return added;
        }
    }

    /// <summary>
    /// Takes the source out of the mix and returns only when the render thread is not inside its mix call and can never
    /// enter it again. The browser frees what the call reads once its own stop returns, so there is no timeout: the wait
    /// lasts exactly as long as the source's own running call. Waiting longer than two seconds is reported while the wait
    /// continues.
    /// </summary>
    /// <param name="source">The source.</param>
    internal void Unregister(MixerSource source)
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
    }

    /// <summary>Queues speech already converted to the mixer rate, as one mono block.</summary>
    /// <param name="samples">The 48 kHz mono samples.</param>
    internal void QueueSpeech(float[] samples) => _speech.Enqueue(samples);

    /// <summary>
    /// Queues one of the host's own sounds to start at the sample of its planned moment, whatever else the run is doing
    /// then, after any queued before it.
    /// </summary>
    /// <param name="sound">The sound, at the mixer rate.</param>
    /// <param name="atNanoseconds">The moment its first frame plays, on the host clock the cycles are stamped with.</param>
    internal void PlaySound(HostSound sound, long atNanoseconds) => _sounds.Enqueue(sound, atNanoseconds);

    /// <summary>Discards speech that has not been mixed yet, including the rest of the block being mixed.</summary>
    internal void ClearSpeech() => _speech.Clear();

    /// <summary>Holds speech at the next buffer boundary, or resumes it.</summary>
    /// <param name="held">Whether speech is held.</param>
    internal void HoldSpeech(bool held) => _speech.Hold(held);

    /// <summary>Hands mixed blocks, then the end of any later silence, and any first failure, to the sink on the main thread.</summary>
    /// <param name="sink">The browser's audio sink.</param>
    internal void DrainTo(IPlatformBrowserAudioSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);

        // The silence's end is read before the queue is drained: a packet produced before it was queued before it was
        // written, so it is drained below and the silence never runs past audio not yet handed over.
        long silentThrough = Volatile.Read(ref _silentThrough);
        while (_mixed.TryRead(_drainLeft, _drainRight, out int frames, out long host))
        {
            if (!_sinkStarted)
            {
                sink.OnAudioStarted(OutputChannels, SampleRate);
                _sinkStarted = true;
            }

            // The sink reads the block planar: the left channel's frames, then the right channel's.
            _drainLeft.AsSpan(0, frames).CopyTo(_drainPlanar);
            _drainRight.AsSpan(0, frames).CopyTo(_drainPlanar.AsSpan(frames));
            sink.OnAudioPacket(_drainPlanar.AsSpan(0, frames * OutputChannels), frames, host / 1_000_000);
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
            _ = Failures.Record(CallbackSites.MixerRender, new AudioDeviceException($"{dropped} mixed audio blocks were dropped because the main thread fell behind."));
        }

        if (!_failureReported && Failure is { } failure)
        {
            _failureReported = true;
            sink.OnAudioError(failure);
        }

        MainThreadTick?.Invoke();
    }

    private static void MixSource(IRedirectedSource mixing, MixerClaim claim, Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (!claim.TryEnter())
        {
            // Removed after this cycle read its snapshot: the browser may already have freed what the source reads.
            return;
        }

        try
        {
            mixing.MixInto(claim.Source, left, right, hostNanoseconds, cycle);
        }
        finally
        {
            claim.Exit();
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
}
