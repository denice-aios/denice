// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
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
    private readonly Dictionary<Guid, LeadStream> _streams = [];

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

    /// <summary>Gets the calls the page took, in order: "play" and "release".</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets or sets a value indicating whether the page answers its prepare call; off, the page never does.</summary>
    internal bool Answers { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the prepare call fails, as a page call does that the page refuses.</summary>
    internal bool PrepareFails { get; set; }

    /// <summary>Gets or sets a value indicating whether the start call fails, as a page call does that the page refuses.</summary>
    internal bool StartFails { get; set; }

    /// <inheritdoc />
    public void Prepare(Guid execution, Action prepared, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(failed);
        Calls.Add("prepare");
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
    }

    /// <inheritdoc />
    public void Start(Guid execution, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(failed);
        Calls.Add("start");
        if (StartFails && !stop.IsCancellationRequested)
        {
            failed("the page's start call failed");
            return;
        }

        if (!stop.IsCancellationRequested && _streams.TryGetValue(execution, out LeadStream? stream))
        {
            stream.Started = true;
        }
    }

    /// <inheritdoc />
    public void Release(Guid execution)
    {
        Calls.Add("release");
        if (_streams.Remove(execution, out LeadStream? stream))
        {
            ServiceLookup.Get<IMixer>().Unregister(stream);
        }
    }

    /// <summary>One browser stream carrying the page's lead.</summary>
    private sealed class LeadStream(FakeLeadInPage page) : IMixerSource
    {
        private long? _opened;
        private volatile bool _started;

        internal bool Started
        {
            get => _started;
            set => _started = value;
        }

        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            long first = MixerClock.Frame(hostNanoseconds);
            if (!Started)
            {
                return;
            }

            _opened ??= first;
            HostSound sound = HostSound.Inviting;
            for (int frame = 0; frame < left.Length; frame++)
            {
                long index = first + frame - _opened.Value - page.LateFrames;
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
