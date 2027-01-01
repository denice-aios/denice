// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Startup;

namespace Denice.Desktop.Audio;

/// <summary>
/// The page's static and hum (Lead-in 50's lead, before its cue), taken live from the browser's own redirected stream and
/// heard at the planned frames through a bounded delay, so what is heard is the current page's samples, never a saved copy
/// (#335). It is armed for one attempt with the lead
/// the page plays, the frame of the mixer's clock its first frame is heard at, the bound and the attempt's browser audio
/// evidence. Only a stream that joined the mixer after it was armed is a candidate. A candidate whose first sounding frame
/// is the lead's is taken out of the mix and checked frame by frame, exactly, as it arrives; a candidate that differs
/// before its frames were relied on gives them back to the mix (late by at most the bound, never lost) and stops being
/// one. Each frame of the carrying stream is heard at its planned frame, never held longer than the bound. The evidence is
/// proven once the whole lead, its final frame included, has arrived exactly, and is lost at the first frame that differs,
/// arrives after it is due, would be held past the bound, when the mixer's cycles skip or repeat a due frame, or when the
/// carrying stream leaves the mixer before the lead is heard to its end. After a loss nothing more of the lead is heard,
/// and the carrying stream stays out of the mix until the lead's last planned frame, so no part of it is heard live
/// either; every other stream is mixed unchanged throughout. Lost is final for the attempt. Render thread, apart from its
/// construction, <see cref="Status"/> and <see cref="StreamLeft"/>; no locks and no allocation after construction.
/// </summary>
internal sealed class BrowserLeadIn
{
    /// <summary>The lead's loss when it arrived earlier than its bound allows: a fixed description.</summary>
    internal const string ArrivedEarly = "the browser's static and hum arrived earlier than their bound allows";

    /// <summary>The lead's loss when the mixer's cycles skipped or repeated part of it: a fixed description.</summary>
    internal const string Misplaced = "the mixer's cycles skipped or repeated part of the browser's static and hum";

    /// <summary>The lead's loss when it did not arrive in time: a fixed description.</summary>
    internal const string Late = "the browser's static and hum did not arrive in time";

    /// <summary>The lead's loss when the stream carrying it ended: a fixed description.</summary>
    internal const string StreamEnded = "the browser stream carrying the static and hum ended";

    /// <summary>The lead's loss when the browser's frames differed from the page's lead: a fixed description.</summary>
    internal const string Different = "the browser's static and hum differed from the page's lead";

    private readonly float[] _expectedLeft;
    private readonly float[] _expectedRight;
    private readonly float[] _heldLeft;
    private readonly float[] _heldRight;
    private readonly float[] _returnedLeft;
    private readonly float[] _returnedRight;
    private readonly int _firstSounding;
    private readonly long _heardFrom;
    private readonly long _eligibleFrom;
    private readonly IStartupEvidence _evidence;
    private MixerClaim? _stream;
    private int _received;
    private int _played;
    private int _status;
    private int _returnedCount;
    private int _returnedFrom;
    private long _firstArrived = -1;
    private long _firstStream = -1;
    private long _firstSound = -1;
    private int _firstSoundExact;
    private long _lateLead = -1;
    private long _keptOutUntil = long.MinValue;
    private long _streamLeadAt = -1;
    private long _misalignedBy;
    private int _misalignedCycle;

    /// <summary>Initializes a new instance of the <see cref="BrowserLeadIn"/> class: armed, nothing taken yet.</summary>
    /// <param name="left">The lead's left channel, as the page plays it.</param>
    /// <param name="right">The lead's right channel.</param>
    /// <param name="heardFromFrame">The frame of the mixer's clock at which the lead's first frame is heard.</param>
    /// <param name="boundFrames">The most frames any arrived frame may be held before it is heard.</param>
    /// <param name="eligibleFromClaim">The first claim sequence that may carry the lead: claims registered after arming.</param>
    /// <param name="evidence">The attempt's browser audio evidence.</param>
    internal BrowserLeadIn(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long heardFromFrame, int boundFrames, long eligibleFromClaim, IStartupEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (left.Length == 0 || right.Length != left.Length)
        {
            throw new ArgumentException("The lead needs frames, the same count on both channels.", nameof(right));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(boundFrames, 1);
        _expectedLeft = left.ToArray();
        _expectedRight = right.ToArray();
        _firstSounding = FirstSounding(_expectedLeft, _expectedRight);
        if (_firstSounding < 0)
        {
            throw new ArgumentException("A lead with no sounding frame proves nothing about the browser's audio.", nameof(left));
        }

        _heldLeft = new float[boundFrames];
        _heldRight = new float[boundFrames];
        _returnedLeft = new float[boundFrames];
        _returnedRight = new float[boundFrames];
        _heardFrom = heardFromFrame;
        _eligibleFrom = eligibleFromClaim;
        _evidence = evidence;
    }

    /// <summary>Where the lead stands.</summary>
    internal enum LeadStatus
    {
        /// <summary>No stream carries it yet.</summary>
        Waiting,

        /// <summary>A stream carries it, and every frame so far is exact.</summary>
        Arriving,

        /// <summary>The whole lead has arrived exactly: the evidence is proven.</summary>
        Proven,

        /// <summary>A frame differed: the evidence is lost.</summary>
        Differed,

        /// <summary>A frame was due before it arrived, or its stream left the mixer: the evidence is lost.</summary>
        Missing,

        /// <summary>A frame would have been held past the bound: the evidence is lost.</summary>
        HeldTooLong,

        /// <summary>The mixer's cycles skipped or repeated a due frame: the evidence is lost.</summary>
        Misaligned,

        /// <summary>The attempt was cancelled: the lead is no longer wanted, and its stream is not heard to its planned end.</summary>
        Cancelled,
    }

    /// <summary>Gets the frame of the mixer's clock at which the lead's first frame is heard.</summary>
    internal long HeardFrom => _heardFrom;

    /// <summary>Gets the first registration that may carry the lead: streams registered before it never can.</summary>
    internal long EligibleFrom => _eligibleFrom;

    /// <summary>Gets the frame of the mixer's clock of the cycle frame that carried the lead's first frame, or -1 before any did.</summary>
    internal long FirstArrived => Volatile.Read(ref _firstArrived);

    /// <summary>
    /// Gets the frame of the mixer's clock of the first cycle in which a stream registered after arming reached the mixer, lead
    /// or not, found or lost, or -1 before any did: when the browser's stream arrived, apart from when the lead in it did.
    /// </summary>
    internal long FirstStream => Volatile.Read(ref _firstStream);

    /// <summary>Gets the mixer frame of the first sounding frame of any stream registered after arming, or -1 before any.</summary>
    internal long FirstSound => Volatile.Read(ref _firstSound);

    /// <summary>Gets whether that first sounding frame was the lead's first sounding frame, bit-exact: 0 none yet, 1 exact, 2 not exact.</summary>
    internal int FirstSoundExact => Volatile.Read(ref _firstSoundExact);

    /// <summary>Gets the mixer frame at which the lead's first sound arrived after the evidence was lost, or -1 when it never did.</summary>
    internal long LateLead => Volatile.Read(ref _lateLead);

    /// <summary>
    /// Gets how far the cycle that lost the lead as misaligned was from where the lead's next frame was due, in frames
    /// (positive: the cycle's place skipped frames, negative: it repeated them); zero before any.
    /// </summary>
    internal long MisalignedBy => Volatile.Read(ref _misalignedBy);

    /// <summary>Gets the length of the cycle that lost the lead as misaligned; zero before any.</summary>
    internal int MisalignedCycleFrames => Volatile.Read(ref _misalignedCycle);

    /// <summary>Gets where the lead stands, from any thread.</summary>
    internal LeadStatus Status => (LeadStatus)Volatile.Read(ref _status);

    /// <summary>Gets the frames of the lead that have arrived exactly.</summary>
    internal int Received => _received;

    /// <summary>
    /// Gets a value indicating whether the lead has nothing left to mix: it ended, heard whole or lost, and every frame
    /// taken from another stream has been given back; render thread.
    /// </summary>
    internal bool Finished => (Lost || _played >= _expectedLeft.Length) && _returnedFrom >= _returnedCount;

    private bool Lost => Status >= LeadStatus.Differed;

    /// <summary>
    /// Takes the lead's frames out of one source's share of a cycle, before it is added to the mix: the frames it takes are
    /// zeroed in place, so the mix carries the rest of that source unchanged, and every other source untouched. A candidate
    /// that differs before any frame of it is heard gets its frames back, added to this cycle.
    /// </summary>
    /// <param name="claim">The source's claim.</param>
    /// <param name="left">The source's left channel for the cycle, alone.</param>
    /// <param name="right">The source's right channel for the cycle, alone.</param>
    /// <param name="cycleFrame">The cycle's first frame on the mixer's clock.</param>
    internal void Take(MixerClaim claim, Span<float> left, Span<float> right, long cycleFrame)
    {
        int frames = Math.Min(left.Length, right.Length);
        NoteStream(claim, cycleFrame);
        NoteFirstSound(claim, left[..frames], right[..frames], cycleFrame);
        if (Lost && OutOfMix(claim, left[..frames], right[..frames], cycleFrame))
        {
            return;
        }

        if (Status == LeadStatus.Proven || claim.Sequence < _eligibleFrom)
        {
            return;
        }

        // A stream mixed as it is while the evidence is lost or another stream is the candidate: its sound is noted, so it can
        // never become the lead's stream later.
        if (Lost || (_stream is not null && !ReferenceEquals(_stream, claim)))
        {
            NoteSound(claim, left[..frames], right[..frames]);
            return;
        }

        int from = 0;
        if (_stream is null && !Begun(claim, left[..frames], right[..frames], cycleFrame, out from))
        {
            return;
        }

        int before = _received;

        for (int frame = from; frame < frames && _received < _expectedLeft.Length; frame++)
        {
            if (!Same(left[frame], _expectedLeft[_received]) || !Same(right[frame], _expectedRight[_received]))
            {
                Differed(left, right, from, frame, before, frames);
                return;
            }

            if (_received - _played >= _heldLeft.Length)
            {
                // The stream carried the lead on through this cycle's last frame, which is where it stands now.
                _streamLeadAt = _received + (frames - frame);
                Lose(LeadStatus.HeldTooLong, ArrivedEarly);
                left[..frames].Clear();
                right[..frames].Clear();
                return;
            }

            _heldLeft[_received % _heldLeft.Length] = left[frame];
            _heldRight[_received % _heldRight.Length] = right[frame];
            left[frame] = 0;
            right[frame] = 0;
            _received++;
        }

        if (_received == _expectedLeft.Length
            && Interlocked.CompareExchange(ref _status, (int)LeadStatus.Proven, (int)LeadStatus.Arriving) == (int)LeadStatus.Arriving)
        {
            _evidence.ReportReady();
        }
    }

    /// <summary>
    /// Adds the lead's frames due in this cycle to the mix, each at its planned frame, found from the cycle's own place on
    /// the mixer's clock; a frame due before it has arrived, or a cycle that skips or repeats due frames, loses the evidence
    /// and ends the lead, so nothing stale or misplaced is ever heard.
    /// </summary>
    /// <param name="left">The mix's left channel for the cycle.</param>
    /// <param name="right">The mix's right channel for the cycle.</param>
    /// <param name="cycleFrame">The cycle's first frame on the mixer's clock.</param>
    internal void MixInto(Span<float> left, Span<float> right, long cycleFrame)
    {
        if (Lost || _played >= _expectedLeft.Length)
        {
            return;
        }

        int frames = Math.Min(left.Length, right.Length);
        long first = cycleFrame - _heardFrom;
        if (first + frames <= 0)
        {
            return;
        }

        if (Math.Max(first, 0) != _played)
        {
            Volatile.Write(ref _misalignedBy, Math.Max(first, 0) - _played);
            Volatile.Write(ref _misalignedCycle, frames);
            Lose(LeadStatus.Misaligned, Misplaced);
            return;
        }

        for (int frame = (int)Math.Max(0, -first); frame < frames && _played < _expectedLeft.Length; frame++)
        {
            if (_played >= _received)
            {
                Lose(LeadStatus.Missing, Late);
                return;
            }

            left[frame] += _heldLeft[_played % _heldLeft.Length];
            right[frame] += _heldRight[_played % _heldRight.Length];
            _played++;
        }
    }

    /// <summary>
    /// Mixes again, in order from this cycle's first frame, the frames of another stream that were taken while it looked
    /// like the lead, so none of its sound is lost; render thread, each cycle after the sources.
    /// </summary>
    /// <param name="left">The mix's left channel for the cycle.</param>
    /// <param name="right">The mix's right channel for the cycle.</param>
    internal void MixReturned(Span<float> left, Span<float> right)
    {
        int frames = Math.Min(left.Length, right.Length);
        int take = Math.Min(frames, _returnedCount - _returnedFrom);
        for (int frame = 0; frame < take; frame++)
        {
            left[frame] += _returnedLeft[_returnedFrom + frame];
            right[frame] += _returnedRight[_returnedFrom + frame];
        }

        _returnedFrom += Math.Max(take, 0);
    }

    /// <summary>
    /// The attempt was cancelled, from any thread: the lead counts no more, and the stream carrying it is kept out of the mix
    /// until the lead's last planned frame or the stream's own last lead frame, whichever is later, so nothing of a cancelled
    /// attempt's lead is heard after this, delayed or live.
    /// </summary>
    internal void Cancel() => Lose(LeadStatus.Cancelled, StartupCoordinator.AttemptCancelled);

    /// <summary>
    /// A stream left the mixer: when it carries the lead and the lead has not been heard to its end, the evidence is lost.
    /// Called by whoever removes the stream, from any thread.
    /// </summary>
    /// <param name="claim">The stream's claim.</param>
    internal void StreamLeft(MixerClaim claim)
    {
        if (ReferenceEquals(Volatile.Read(ref _stream), claim) && Volatile.Read(ref _played) < _expectedLeft.Length)
        {
            Lose(LeadStatus.Missing, StreamEnded);
        }
    }

    private static bool Same(float actual, float expected) => BitConverter.SingleToInt32Bits(actual) == BitConverter.SingleToInt32Bits(expected);

    // A stream's cycle mixed as it is: once it has any sound, the stream can never start the lead.
    private static void NoteSound(MixerClaim claim, ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (!claim.Sounded && FirstSounding(left, right) >= 0)
        {
            claim.Sounded = true;
        }
    }

    private static int FirstSounding(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        int l = left.IndexOfAnyExcept(0f);
        int r = right.IndexOfAnyExcept(0f);
        if (l < 0)
        {
            return r;
        }

        return r < 0 ? l : Math.Min(l, r);
    }

    // Once the evidence is lost: the carrying stream stays out of the mix until the lead's last planned frame, or the last
    // frame of a lead found only after the loss, and its own frames that still carry the lead stay out after that: the
    // stream plays on from its last frame whatever frames the mixer's cycles skipped, so its lead can run past the planned
    // last frame. The rest of its sound is mixed. A stream that starts the lead after the loss is found and kept out too.
    private bool OutOfMix(MixerClaim claim, Span<float> left, Span<float> right, long cycleFrame)
    {
        if (_stream is not null && ReferenceEquals(_stream, claim))
        {
            int frames = Math.Min(left.Length, right.Length);
            if (_streamLeadAt < 0)
            {
                _streamLeadAt = _received;
            }

            int carrying = (int)Math.Clamp(_expectedLeft.Length - _streamLeadAt, 0, frames);
            _streamLeadAt += frames;
            if (cycleFrame < Math.Max(_heardFrom + _expectedLeft.Length, _keptOutUntil))
            {
                left.Clear();
                right.Clear();
            }
            else if (carrying > 0)
            {
                left[..carrying].Clear();
                right[..carrying].Clear();
            }

            return true;
        }

        return _stream is null && claim.Sequence >= _eligibleFrom && KeptOut(claim, left, right, cycleFrame);
    }

    // After the evidence was lost and before any stream carried the lead: a stream whose first sound is the lead's, the lead
    // started late, is never heard. It stays out of the mix to the lead's end, whatever the page's release does.
    private bool KeptOut(MixerClaim claim, Span<float> left, Span<float> right, long cycleFrame)
    {
        int from = FirstSounding(left, right);
        if (from < 0)
        {
            return false;
        }

        if (claim.Sounded || !Same(left[from], _expectedLeft[_firstSounding]) || !Same(right[from], _expectedRight[_firstSounding]))
        {
            claim.Sounded = true;
            return false;
        }

        _stream = claim;
        Volatile.Write(ref _lateLead, cycleFrame + from);
        _keptOutUntil = cycleFrame + from + (_expectedLeft.Length - _firstSounding);
        _streamLeadAt = _firstSounding + (Math.Min(left.Length, right.Length) - from);
        left.Clear();
        right.Clear();
        return true;
    }

    // Notes the first sounding frame of any stream registered after arming, and whether it is the lead's own: a failed
    // start then says whether nothing sounded before the due frame or something other than the lead sounded first.
    private void NoteFirstSound(MixerClaim claim, ReadOnlySpan<float> left, ReadOnlySpan<float> right, long cycleFrame)
    {
        if (claim.Sequence < _eligibleFrom || _firstSound >= 0)
        {
            return;
        }

        int from = FirstSounding(left, right);
        if (from < 0)
        {
            return;
        }

        bool exact = Same(left[from], _expectedLeft[_firstSounding]) && Same(right[from], _expectedRight[_firstSounding]);
        Volatile.Write(ref _firstSoundExact, exact ? 1 : 2);
        Volatile.Write(ref _firstSound, cycleFrame + from);
    }

    // Notes the first cycle in which a stream registered after arming reached the mixer.
    private void NoteStream(MixerClaim claim, long cycleFrame)
    {
        if (claim.Sequence >= _eligibleFrom && _firstStream < 0)
        {
            Volatile.Write(ref _firstStream, cycleFrame);
        }
    }

    // Finds the lead's start in a stream's cycle and notes the frame that carried it.
    private bool Begun(MixerClaim claim, Span<float> left, Span<float> right, long cycleFrame, out int from)
    {
        if (!TryBegin(claim, left, right, out from))
        {
            return false;
        }

        Volatile.Write(ref _firstArrived, cycleFrame + from);
        return true;
    }

    /// <summary>
    /// Makes a stream the candidate when its first sounding frame is the lead's first sounding frame; silence, or a stream
    /// whose first sound is not the lead's, is mixed as it is.
    /// </summary>
    /// <param name="claim">The stream's claim.</param>
    /// <param name="left">The stream's left channel for the cycle.</param>
    /// <param name="right">The stream's right channel for the cycle.</param>
    /// <param name="from">The cycle's frame the lead's first sounding frame is at.</param>
    /// <returns>Whether the stream is now the candidate.</returns>
    private bool TryBegin(MixerClaim claim, Span<float> left, Span<float> right, out int from)
    {
        from = FirstSounding(left, right);
        if (from < 0)
        {
            return false;
        }

        // Only a stream's first sound can start the lead: a stream that already sounded otherwise, or whose first sound is
        // not the lead's, is mixed as it is from here on, whatever a later cycle's first sound happens to be.
        if (claim.Sounded || !Same(left[from], _expectedLeft[_firstSounding]) || !Same(right[from], _expectedRight[_firstSounding]))
        {
            claim.Sounded = true;
            return false;
        }

        _stream = claim;
        _received = _firstSounding;
        left[..from].Clear();
        right[..from].Clear();
        _ = Interlocked.CompareExchange(ref _status, (int)LeadStatus.Arriving, (int)LeadStatus.Waiting);
        return true;
    }

    /// <summary>
    /// A frame of the stream differed. While none of the lead has been heard, the stream was only a candidate. When it fell
    /// silent, it was the page's lead and the page was muted: its frames are dropped, never heard, and the lead waits for
    /// another stream. When it went on with other sound, it was another stream: none of its frames is lost. Those taken in
    /// this cycle go back where they were, and those taken in earlier cycles are mixed again from this cycle's first frame
    /// on, across as many cycles as they need, late by at most the bound. Once the lead has begun to be heard, the evidence
    /// is lost and the stream stays out of the mix.
    /// </summary>
    /// <param name="left">The source's left channel for the cycle.</param>
    /// <param name="right">The source's right channel for the cycle.</param>
    /// <param name="from">The cycle's first frame taken.</param>
    /// <param name="frame">The frame that differed.</param>
    /// <param name="before">The lead frames received before this cycle.</param>
    /// <param name="frames">The cycle's frames.</param>
    private void Differed(Span<float> left, Span<float> right, int from, int frame, int before, int frames)
    {
        if (_played == 0 && Status == LeadStatus.Arriving)
        {
            // Silence is the page muting its lead only for a stream that arrived within the bound of the lead's due frame. A
            // stream that arrived earlier could never have been heard as the lead, so its frames go back like any other.
            bool withinBound = _heardFrom + _firstSounding - Volatile.Read(ref _firstArrived) <= _heldLeft.Length;
            bool muted = withinBound && Same(left[frame], 0f) && Same(right[frame], 0f);
            if (!muted)
            {
                // It went on with other sound: another stream, mixed as it is from now on.
                _stream!.Sounded = true;
                for (int at = from; at < frame; at++)
                {
                    int index = before + (at - from);
                    left[at] = _heldLeft[index % _heldLeft.Length];
                    right[at] = _heldRight[index % _heldRight.Length];
                }

                _returnedFrom = 0;
                _returnedCount = before - _firstSounding;
                for (int index = 0; index < _returnedCount; index++)
                {
                    int held = _firstSounding + index;
                    _returnedLeft[index] = _heldLeft[held % _heldLeft.Length];
                    _returnedRight[index] = _heldRight[held % _heldRight.Length];
                }
            }
            else
            {
                left[from..frames].Clear();
                right[from..frames].Clear();
            }

            _stream = null;
            _received = 0;
            _ = Interlocked.CompareExchange(ref _status, (int)LeadStatus.Waiting, (int)LeadStatus.Arriving);
            return;
        }

        // The differing frame took the lead's place in the stream, which carried it on through this cycle's last frame.
        _streamLeadAt = _received + (frames - frame);
        Lose(LeadStatus.Differed, Different);
        left[..frames].Clear();
        right[..frames].Clear();
    }

    private void Lose(LeadStatus status, string reason)
    {
        int seen = Volatile.Read(ref _status);
        while (seen < (int)LeadStatus.Differed)
        {
            int was = Interlocked.CompareExchange(ref _status, (int)status, seen);
            if (was == seen)
            {
                _evidence.ReportLost(reason);
                return;
            }

            seen = was;
        }
    }
}
