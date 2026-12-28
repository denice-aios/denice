// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored channels, baked ahead of time (<see cref="OrbMotionBake"/>) so the orb only plays: for each clip the
/// orb's look at every 60 Hz frame from the clip's start (the boot clips' the approved animation's look,
/// <see cref="BootShow.LookAt"/>; a showing's clips their beats, <see cref="OrbShowingBeats"/>); for each of the jitter's
/// stored variations its draws at each frame (its flicker, the radius knock and the whole orb's knock) and the tumble it
/// starts; one table of shakes every point reads from; and a showing's figure tracks: one figure becoming the next, a logo's
/// coin flipping and a held text's sway. A frame looks up the stored frame at or before its time.
/// </summary>
internal sealed class OrbOpening
{
    /// <summary>The stored frames per second.</summary>
    internal const int FramesPerSecond = 60;

    /// <summary>The look's channels per stored frame: radius, density, filaments, core, morph, jitter and fade.</summary>
    internal const int LookChannels = 7;

    /// <summary>The jitter's draws per stored frame: flicker gate, flicker, radius knock, knock x and knock y.</summary>
    internal const int JitterChannels = 5;

    /// <summary>The tumble's angles per stored frame: x, y and z.</summary>
    internal const int SpinChannels = 3;

    /// <summary>The boot clips: lead-in, loop and jitter to start.</summary>
    internal const int BootClips = 3;

    /// <summary>The clips with stored looks, one track each, by the clip's number: every clip; the idle orb's is its one look.</summary>
    internal const int Clips = (int)OrbClip.JitterToFigure + 1;

    /// <summary>The figure tracks: one figure becoming the next, a logo's coin flipping and a held text's sway.</summary>
    internal const int FigureTracks = 3;

    private const int ChangeTrack = 0;
    private const int FlipTrack = 1;
    private const int SwayTrack = 2;

    private readonly float[][] _looks;
    private readonly float[][] _jitter;
    private readonly float[][] _spin;
    private readonly float[] _shakes;
    private readonly float[][] _figure;

    private OrbOpening(float[][] looks, float[][] jitter, float[][] spin, float[] shakes, float[][] figure)
    {
        _looks = looks;
        _jitter = jitter;
        _spin = spin;
        _shakes = shakes;
        _figure = figure;
    }

    /// <summary>Gets the jitter's stored variations.</summary>
    internal int JitterVariations => _jitter.Length;

    /// <summary>Gets the stored looks: per clip, each frame's channels.</summary>
    internal IReadOnlyList<float[]> Looks => _looks;

    /// <summary>Gets each jitter variation's draws, each frame's channels.</summary>
    internal IReadOnlyList<float[]> Jitter => _jitter;

    /// <summary>Gets each jitter variation's tumble, each frame's angles.</summary>
    internal IReadOnlyList<float[]> Spin => _spin;

    /// <summary>Gets the shake table, centred draws in [-0.5, 0.5).</summary>
    internal ReadOnlySpan<float> Shakes => _shakes;

    /// <summary>Gets the figure tracks: one figure becoming the next, a logo's coin flipping and one sway of a held text.</summary>
    internal IReadOnlyList<float[]> Figure => _figure;

    /// <summary>Creates the channels from their stored parts, checking that they line up.</summary>
    /// <param name="looks">Per clip: each frame's look channels.</param>
    /// <param name="jitter">Per jitter variation: each frame's jitter draws.</param>
    /// <param name="spin">Per jitter variation: each frame's tumble.</param>
    /// <param name="shakes">The shake table, its length a power of two.</param>
    /// <param name="figure">The figure tracks: the change's share, the flip's turns and one sway's angle at each frame.</param>
    /// <returns>The channels.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbOpening Create(float[][] looks, float[][] jitter, float[][] spin, float[] shakes, float[][] figure)
    {
        ArgumentNullException.ThrowIfNull(looks);
        ArgumentNullException.ThrowIfNull(jitter);
        ArgumentNullException.ThrowIfNull(spin);
        ArgumentNullException.ThrowIfNull(shakes);
        ArgumentNullException.ThrowIfNull(figure);
        bool lined = looks.Length == Clips && looks.All(track => track.Length > 0 && track.Length % LookChannels == 0)
            && jitter.Length > 0 && spin.Length == jitter.Length
            && jitter.All(track => track.Length > 0 && track.Length % JitterChannels == 0)
            && spin.All(track => track.Length > 0 && track.Length % SpinChannels == 0)
            && shakes.Length > 0 && (shakes.Length & (shakes.Length - 1)) == 0
            && figure.Length == FigureTracks && figure.All(track => track.Length > 0);
        if (!lined)
        {
            throw new InvalidDataException("The orb's stored channels do not line up.");
        }

        return new OrbOpening(looks, jitter, spin, shakes, figure);
    }

    /// <summary>Gets the stored frame at or before a time.</summary>
    /// <param name="seconds">The time into a clip.</param>
    /// <returns>The frame, from zero.</returns>
    internal static int Frame(double seconds) => Math.Max(0, (int)Math.Floor((seconds * FramesPerSecond) + 1e-6));

    /// <summary>Gets the orb's look at a time of a clip: its stored look, or the orb at idle.</summary>
    /// <param name="clip">The clip.</param>
    /// <param name="seconds">The time into the clip, from its first step.</param>
    /// <returns>The look.</returns>
    internal OrbLook Look(OrbClip clip, double seconds)
    {
        if (clip == OrbClip.Idle)
        {
            return OrbLook.Idle;
        }

        float[] track = _looks[(int)clip];
        int at = Math.Min(Frame(seconds), (track.Length / LookChannels) - 1) * LookChannels;
        return new OrbLook(track[at], track[at + 1], track[at + 2], track[at + 3], track[at + 4], track[at + 5], track[at + 6]);
    }

    /// <summary>Gets a jitter variation's draws at a time of the clip; after its last stored frame, draws that move nothing.</summary>
    /// <param name="route">The variation.</param>
    /// <param name="seconds">The time into the clip.</param>
    /// <returns>The draws.</returns>
    internal JitterDraws Draws(int route, double seconds)
    {
        float[] track = _jitter[route];
        int frame = Frame(seconds);
        if (frame >= track.Length / JitterChannels)
        {
            return JitterDraws.None;
        }

        int at = frame * JitterChannels;
        return new JitterDraws(track[at], track[at + 1], track[at + 2], track[at + 3], track[at + 4]);
    }

    /// <summary>Gets the tumble a jitter variation has turned the orb by at a time of the clip.</summary>
    /// <param name="route">The variation.</param>
    /// <param name="seconds">The time into the clip.</param>
    /// <param name="angles">The angles about x, y and z.</param>
    internal void Tumble(int route, double seconds, Span<double> angles)
    {
        float[] track = _spin[route];
        int at = Math.Min(Frame(seconds), (track.Length / SpinChannels) - 1) * SpinChannels;
        angles[0] = track[at];
        angles[1] = track[at + 1];
        angles[2] = track[at + 2];
    }

    /// <summary>Gets how far one figure has become the next at a time of the change, 0..1; 1 once it has.</summary>
    /// <param name="seconds">The time into the change.</param>
    /// <returns>The share.</returns>
    internal double Change(double seconds) => Held(_figure[ChangeTrack], seconds);

    /// <summary>Gets a logo's coin's turns at a time of its flip; half a turn once it has flipped.</summary>
    /// <param name="seconds">The time into the flip.</param>
    /// <returns>The turns.</returns>
    internal double Flip(double seconds) => Held(_figure[FlipTrack], seconds);

    /// <summary>Gets a held text's sway at a time of its hold, in radians: its one stored sway, played over and over.</summary>
    /// <param name="seconds">The time it has been held.</param>
    /// <returns>The angle about its upright axis.</returns>
    internal double Sway(double seconds)
    {
        float[] track = _figure[SwayTrack];
        return track[Frame(seconds) % track.Length];
    }

    /// <summary>Gets one stored shake.</summary>
    /// <param name="index">Any index; it wraps around the table.</param>
    /// <returns>A centred draw in [-0.5, 0.5).</returns>
    internal double Shake(int index) => _shakes[index & (_shakes.Length - 1)];

    // A track's stored frame at or before a time, its last once past its end.
    private static double Held(float[] track, double seconds) => track[Math.Min(Frame(seconds), track.Length - 1)];

    /// <summary>One frame of the jitter's stored draws, each as the approved orb drew it.</summary>
    /// <param name="Gate">The flicker's gate, 0..1: the light drops to a quarter when it is under 0.35 of the jitter.</param>
    /// <param name="Flicker">The flicker's centred draw.</param>
    /// <param name="Scale">The radius knock's centred draw.</param>
    /// <param name="KnockX">The orb's horizontal knock, a centred draw.</param>
    /// <param name="KnockY">The orb's vertical knock, a centred draw.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct JitterDraws(double Gate, double Flicker, double Scale, double KnockX, double KnockY)
    {
        /// <summary>Gets draws that move nothing: no flicker and no knock.</summary>
        internal static JitterDraws None { get; } = new(1, 0, 0, 0, 0);
    }
}
