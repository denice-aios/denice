// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Startup;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The application page as a fake browser plays the start's warm-up lead: asked to play, it opens one browser stream in
/// the mixer, as a redirected Chromium stream joins it, and plays Lead-in 50's samples before its cue from the next frame
/// the mixer renders, or as a test scripts it: silent, later by some frames, or falling silent partway. Releasing the
/// execution takes the stream out of the mixer. Records each call.
/// </summary>
internal sealed class FakeLeadInPage : ILeadInPage
{
    /// <summary>What the fake page answers for a repair whose clock advanced.</summary>
    internal const string RecoveredEvidence = "the page checked 1 audio context(s), woke 0 and opened 1 silent one; its output time advanced from 0 s to 0.00035 s at page ms 9000";

    private readonly Dictionary<Guid, LeadStream> _streams = [];
    private LeadStream? _latest;
    private Action? _unanswered;

    /// <summary>How the fake page plays the lead.</summary>
    internal enum Playing
    {
        /// <summary>The lead, exactly, from the stream's first frame.</summary>
        Exactly,

        /// <summary>The stream opens and stays silent: the page is muted.</summary>
        Silent,

        /// <summary>The lead falls silent at <see cref="SilentFrom"/>, partway through.</summary>
        Interrupted,
    }

    /// <summary>Gets or sets how the page plays the lead.</summary>
    internal Playing Plays { get; set; } = Playing.Exactly;

    /// <summary>Gets or sets how many frames after the stream opens the lead's first frame plays.</summary>
    internal int LateFrames { get; set; }

    /// <summary>Gets or sets the lead frame from which an interrupted lead is silent.</summary>
    internal int SilentFrom { get; set; } = 60_000;

    /// <summary>Gets how many streams have been started: one for each attempt that started the lead.</summary>
    internal int Starts { get; private set; }

    /// <summary>Gets the lead frame the latest started stream has reached, -1 before any.</summary>
    internal long LatestPlayed => _latest?.Played ?? -1;

    /// <summary>Gets the calls the page took, in order: "play" and "release".</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the page execution each call in <see cref="Calls"/> named, in the same order.</summary>
    internal List<Guid> Executions { get; } = [];

    /// <summary>Gets or sets a value indicating whether the page answers its prepare call; off, the page never does.</summary>
    internal bool Answers { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the prepare call fails, as a page call does that the page refuses.</summary>
    internal bool PrepareFails { get; set; }

    /// <summary>Gets or sets a value indicating whether the start call fails, as a page call does that the page refuses.</summary>
    internal bool StartFails { get; set; }

    /// <summary>
    /// Gets or sets how the page answers a Web Audio repair: never (null, the default), by opening a silent context whose
    /// stream joins the mixer and answering that its clock advanced ("recovers"), the same while, in the first repair only,
    /// another browser stream leaves the mixer, as the previous check's does once released ("recovers-as-another-leaves"), the same with no stream
    /// joining ("no-stream"), the same with a stream that joins and leaves again before the answer ("joins-and-leaves"), the
    /// same as "recovers" with a browser audio failure recorded during the check ("fails-during"), or by refusing it
    /// ("refuses").
    /// </summary>
    internal string? Repairs { get; set; }

    /// <summary>Gets each repair call and repair release, in order, as "recover" and "release".</summary>
    internal List<string> RepairCalls { get; } = [];

    /// <summary>Gets the execution each repair call named, in order.</summary>
    internal List<Guid> RepairExecutions { get; } = [];

    /// <inheritdoc />
    public void Prepare(Guid execution, Action prepared, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(failed);
        Calls.Add("prepare");
        Executions.Add(execution);
        if (stop.IsCancellationRequested)
        {
            return;
        }

        if (PrepareFails)
        {
            failed("the page's prepare call failed");
            return;
        }

        // As a real page, the prepared context's stream reaches the mixer at once, silent until the lead is started.
        var stream = new LeadStream(this);
        _streams[execution] = stream;
        ServiceLookup.Get<IMixer>().Register(stream);
        if (Answers)
        {
            prepared();
        }
        else
        {
            _unanswered = prepared;
        }
    }

    /// <inheritdoc />
    public void Start(Guid execution, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(failed);
        Calls.Add("start");
        Executions.Add(execution);
        if (StartFails && !stop.IsCancellationRequested)
        {
            failed("the page's start call failed");
            return;
        }

        if (!stop.IsCancellationRequested && _streams.TryGetValue(execution, out LeadStream? stream))
        {
            stream.Started = true;
            Starts++;
            _latest = stream;
        }
    }

    /// <inheritdoc />
    public void Recover(Guid execution, Action<int, string> recovered, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(recovered);
        ArgumentNullException.ThrowIfNull(failed);
        if (Executions.Contains(execution))
        {
            throw new InvalidOperationException("The repair named the startup lead's execution: a run whose Web Audio goes Down needs identities in sequence, as the real generator's are.");
        }

        RepairCalls.Add("recover");
        RepairExecutions.Add(execution);
        switch (Repairs)
        {
            case "recovers" or "recovers-as-another-leaves" or "fails-during":
                if (string.Equals(Repairs, "recovers-as-another-leaves", StringComparison.Ordinal) && RepairCalls.Count(static call => string.Equals(call, "recover", StringComparison.Ordinal)) == 1)
                {
                    Guid leaving = _streams.Keys.First(other => !RepairExecutions.Contains(other));
                    _ = _streams.Remove(leaving, out LeadStream? left);
                    ServiceLookup.Get<IMixer>().Unregister(left!);
                }

                // As a real page: the silent context's stream joins the mixer, then its clock has advanced.
                var stream = new LeadStream(this);
                _streams[execution] = stream;
                ServiceLookup.Get<IMixer>().Register(stream);
                if (string.Equals(Repairs, "fails-during", StringComparison.Ordinal))
                {
                    _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.Redirection, new RedirectionException("A browser audio stream was refused during the check."));
                }

                recovered(1, RecoveredEvidence);
                break;
            case "no-stream":
                recovered(1, RecoveredEvidence);
                break;
            case "joins-and-leaves":
                var gone = new LeadStream(this);
                _ = ServiceLookup.Get<IMixer>().Register(gone);
                ServiceLookup.Get<IMixer>().Unregister(gone);
                recovered(1, RecoveredEvidence);
                break;
            case "refuses":
                failed(PageLeadIn.NotRecovered);
                break;
            default:
                break;
        }
    }

    /// <inheritdoc />
    public void Release(Guid execution)
    {
        if (RepairExecutions.Contains(execution))
        {
            RepairCalls.Add("release");
            if (_streams.Remove(execution, out LeadStream? repaired))
            {
                ServiceLookup.Get<IMixer>().Unregister(repaired);
            }

            return;
        }

        Calls.Add("release");
        Executions.Add(execution);
        if (_streams.Remove(execution, out LeadStream? stream))
        {
            ServiceLookup.Get<IMixer>().Unregister(stream);
        }
    }

    /// <summary>Answers the prepare call it left unanswered, as a page prepared late does.</summary>
    /// <returns>Whether a prepare call was left unanswered.</returns>
    internal bool AnswerLate()
    {
        Action? prepared = _unanswered;
        _unanswered = null;
        prepared?.Invoke();
        return prepared is not null;
    }

    /// <summary>
    /// One browser stream carrying the page's lead: from its first pull after the start it plays its samples in order, one
    /// cycle's worth per pull, as a Chromium stream does, whatever each cycle's host moment says.
    /// </summary>
    private sealed class LeadStream(FakeLeadInPage page) : IMixerSource
    {
        private long _pulled;
        private long _played = -1;
        private volatile bool _started;

        internal bool Started
        {
            get => _started;
            set => _started = value;
        }

        internal long Played => Volatile.Read(ref _played);

        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            if (!Started)
            {
                return;
            }

            long first = _pulled;
            _pulled += left.Length;
            Volatile.Write(ref _played, _pulled - 1 - page.LateFrames);
            HostSound sound = HostSound.Inviting;
            for (int frame = 0; frame < left.Length; frame++)
            {
                long index = first + frame - page.LateFrames;
                if (index < 0 || index >= sound.CueFrame || page.Plays == Playing.Silent || (page.Plays == Playing.Interrupted && index >= page.SilentFrom))
                {
                    continue;
                }

                left[frame] += sound.LeadLeft[(int)index];
                right[frame] += sound.LeadRight[(int)index];
            }
        }
    }
}
