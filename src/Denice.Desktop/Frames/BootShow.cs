// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Frames;

/// <summary>
/// The boot show the host draws from the window's first frame (orb-startup.html): the orb starts tight, its core becomes
/// the Adaptive AI Enterprise mark, an abrupt jitter switches it on with the Inviting sound, and it opens into the Denice orb
/// at idle. Its beats are the approved animation's lengths, and each is its minimum hold: tight 0-0.6 s, the mark
/// 0.6-2.0 s, the jitter 2.0-2.35 s, the opening 2.35-3.9 s and idle 3.9-4.5 s. Readiness drives it, as Tim agreed: the mark
/// holds as a live core mode until Denice is ready, and the jitter with its sound fires at ready; a fast start plays
/// straight through. Tim: "some parts of it (liek the Adaptive AI enterprise logo) should be held for min time." The show
/// follows the page's motion preference until ready, and keeps the one it had at ready for the rest. When idle's beat ends
/// the show has finished, which the start's timeline records once. Times are seconds on the run's frame clock. Called on
/// the desktop's main thread only.
/// </summary>
internal sealed class BootShow
{
    /// <summary>The mark beat's start: the core starts becoming the mark.</summary>
    internal const double MarkFrom = 0.6;

    /// <summary>The jitter beat's start at the earliest: the mark's minimum hold ends here.</summary>
    internal const double JitterFrom = 2.0;

    /// <summary>The opening beat's start: the orb opens into the Denice orb.</summary>
    internal const double OpenFrom = 2.35;

    /// <summary>The idle beat's start: the Denice orb at idle.</summary>
    internal const double IdleFrom = 3.9;

    /// <summary>The show's end, when idle's beat has run.</summary>
    internal const double End = 4.5;

    private const double MarkRadius = 0.75;
    private readonly HostSound _sound;
    private readonly HostSound _reducedSound;
    private readonly Action<HostSound> _play;
    private readonly IStartupTimeline _startup;
    private HostSound? _readySound;
    private double _soundAt = double.PositiveInfinity;
    private double _jitterAt = double.PositiveInfinity;
    private bool _reduced;
    private bool _soundPlayed;

    private BootShow(HostSound sound, HostSound reducedSound, Action<HostSound> play, IStartupTimeline startup)
    {
        _sound = sound;
        _reducedSound = reducedSound;
        _play = play;
        _startup = startup;
    }

    /// <summary>Gets a value indicating whether the show has reached idle's end.</summary>
    internal bool Finished { get; private set; }

    /// <summary>Gets a value indicating whether Denice's readiness has reached the show.</summary>
    internal bool IsReady => _readySound is not null;

    /// <summary>Gets the time the jitter starts, once ready has reached the show; otherwise positive infinity.</summary>
    internal double JitterAt => _jitterAt;

    /// <summary>Creates the show with the embedded Inviting sounds.</summary>
    /// <param name="play">Plays a sound into the speakers and the recording.</param>
    /// <param name="startup">The start's timeline, which records the show's end.</param>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create(Action<HostSound> play, IStartupTimeline startup) =>
        Create(HostSound.Inviting, HostSound.InvitingReduced, play, startup);

    /// <summary>Creates the show with the given sounds.</summary>
    /// <param name="sound">The sound played at the jitter, lined up on its cue.</param>
    /// <param name="reducedSound">The sound played instead with reduced motion.</param>
    /// <param name="play">Plays a sound into the speakers and the recording.</param>
    /// <param name="startup">The start's timeline, which records the show's end.</param>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create(HostSound sound, HostSound reducedSound, Action<HostSound> play, IStartupTimeline startup)
    {
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentNullException.ThrowIfNull(reducedSound);
        ArgumentNullException.ThrowIfNull(play);
        ArgumentNullException.ThrowIfNull(startup);
        return new BootShow(sound, reducedSound, play, startup);
    }

    /// <summary>
    /// Gets the orb's look at a time of the show on its own beats, with no hold: the approved animation's look (orb-startup.js
    /// lookAt). Reduced motion has no jitter and nothing moves; each change is a quick fade.
    /// </summary>
    /// <param name="t">The show's time in seconds.</param>
    /// <param name="reduced">Whether the reader prefers reduced motion.</param>
    /// <returns>The look.</returns>
    internal static OrbLook LookAt(double t, bool reduced)
    {
        if (t < JitterFrom)
        {
            return t < MarkFrom ? TightLook(t, reduced) : MarkLook(t, reduced);
        }

        if (reduced)
        {
            return ReducedAfterMark(t);
        }

        return t < OpenFrom ? JitterLook(t) : OpenLook(t);
    }

    /// <summary>Follows the page's motion preference; once ready has reached the show, the preference it had then stays.</summary>
    /// <param name="reduced">Whether the reader prefers reduced motion.</param>
    internal void FollowMotion(bool reduced)
    {
        if (!IsReady)
        {
            _reduced = reduced;
        }
    }

    /// <summary>
    /// Denice is ready: the jitter starts once the mark has had its minimum hold, and its sound starts its lead before it.
    /// Only the first call counts.
    /// </summary>
    /// <param name="seconds">The time ready reached the show.</param>
    internal void Ready(double seconds)
    {
        if (IsReady)
        {
            return;
        }

        HostSound sound = _reduced ? _reducedSound : _sound;
        _readySound = sound;
        if (seconds + sound.LeadSeconds <= JitterFrom)
        {
            _soundAt = JitterFrom - sound.LeadSeconds;
            _jitterAt = JitterFrom;
        }
        else
        {
            _soundAt = seconds;
            _jitterAt = seconds + sound.LeadSeconds;
        }
    }

    /// <summary>
    /// Gets the orb's look for a frame, playing the sound when its lead before the jitter is reached and recording the show's
    /// end when idle's beat has run.
    /// </summary>
    /// <param name="seconds">The frame's time.</param>
    /// <returns>The look.</returns>
    internal OrbLook Advance(double seconds)
    {
        if (_readySound is { } sound && !_soundPlayed && seconds >= _soundAt)
        {
            _soundPlayed = true;
            _play(sound);
        }

        if (seconds < _jitterAt)
        {
            // Before the jitter: the beats play to the mark, which holds there as a live core mode until ready.
            return seconds < JitterFrom ? LookAt(seconds, _reduced) : MarkLook(JitterFrom, _reduced);
        }

        double t = JitterFrom + (seconds - _jitterAt);
        if (t >= End && !Finished)
        {
            Finished = true;
            _startup.ShowFinished();
        }

        return LookAt(Math.Min(t, End), _reduced);
    }

    private static double Smooth(double x) => OrbLook.Smooth(x);

    private static double Mix(double from, double to, double u) => (from * (1 - u)) + (to * u);

    private static OrbLook TightLook(double t, bool reduced) =>
        OrbLook.Tight with { Fade = Smooth(t / (reduced ? 0.2 : 0.25)), Still = reduced };

    /// <summary>The mark beat; at <see cref="JitterFrom"/> it is the formed mark the show holds until ready.</summary>
    private static OrbLook MarkLook(double t, bool reduced)
    {
        if (reduced)
        {
            // The tight orb fades out, then the mark fades in.
            const double markIn = 0.7;
            double fade = t < markIn ? 1 - Smooth((t - MarkFrom) / 0.1) : Smooth((t - markIn) / 0.1);
            return OrbLook.Tight with { Radius = MarkRadius, Morph = 1, Filaments = 0.1, Fade = fade, Still = true };
        }

        double u = Smooth((t - MarkFrom) / 0.55);
        return OrbLook.Tight with { Radius = Mix(OrbLook.Tight.Radius, MarkRadius, u), Morph = u, Filaments = Mix(0.5, 0.1, u) };
    }

    private static OrbLook JitterLook(double t)
    {
        double k = (t - JitterFrom) / (OpenFrom - JitterFrom);
        double morph = t < JitterFrom + 0.1 ? 1 : 1 - Smooth((t - JitterFrom - 0.1) / 0.15);
        return OrbLook.Tight with { Radius = MarkRadius, Filaments = 0.25 + (0.75 * k), Morph = morph, Jitter = 1 - (0.4 * k) };
    }

    private static OrbLook OpenLook(double t)
    {
        double u = Smooth((t - OpenFrom) / (IdleFrom - OpenFrom));
        OrbLook idle = OrbLook.Idle;
        return idle with
        {
            Radius = Mix(MarkRadius, idle.Radius, u),
            Density = Mix(OrbLook.Tight.Density, idle.Density, u),
            Core = Mix(OrbLook.Tight.Core, idle.Core, u),
            Filaments = Mix(1, idle.Filaments, u),
        };
    }

    /// <summary>Reduced motion after the mark: the mark fades out, then the idle orb fades in, still.</summary>
    private static OrbLook ReducedAfterMark(double t)
    {
        const double markOut = 0.15;
        return t < JitterFrom + markOut
            ? OrbLook.Tight with { Radius = MarkRadius, Morph = 1, Filaments = 0.1, Fade = 1 - Smooth((t - JitterFrom) / markOut), Still = true }
            : OrbLook.Idle with { Fade = Smooth((t - JitterFrom - markOut) / 0.2), Still = true };
    }
}
