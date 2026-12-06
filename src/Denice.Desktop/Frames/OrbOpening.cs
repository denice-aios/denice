// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The boot show's stored channels, baked ahead of time (<see cref="OrbMotionBake"/>) so the opening only plays: for each
/// boot clip the orb's look at every 60 Hz frame, in full and in reduced motion (the approved animation's look,
/// <see cref="BootShow.LookAt"/>); for each Jitter-to-start route the jitter's draws at each frame (its flicker, the radius
/// knock and the whole orb's knock) and the tumble it starts; and one table of shakes every point reads from. A frame looks up
/// the stored frame at or before its time.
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

    /// <summary>The boot clips with stored looks: lead-in, loop and jitter to start.</summary>
    internal const int BootClips = 3;

    private readonly float[][] _looks;
    private readonly float[][] _jitter;
    private readonly float[][] _spin;
    private readonly float[] _shakes;

    private OrbOpening(float[][] looks, float[][] jitter, float[][] spin, float[] shakes)
    {
        _looks = looks;
        _jitter = jitter;
        _spin = spin;
        _shakes = shakes;
    }

    /// <summary>Gets the Jitter-to-start routes with stored draws.</summary>
    internal int JitterRoutes => _jitter.Length;

    /// <summary>Gets the stored looks: per boot clip, full motion then reduced, each frame's channels.</summary>
    internal IReadOnlyList<float[]> Looks => _looks;

    /// <summary>Gets each Jitter-to-start route's draws, each frame's channels.</summary>
    internal IReadOnlyList<float[]> Jitter => _jitter;

    /// <summary>Gets each Jitter-to-start route's tumble, each frame's angles.</summary>
    internal IReadOnlyList<float[]> Spin => _spin;

    /// <summary>Gets the shake table, centred draws in [-0.5, 0.5).</summary>
    internal ReadOnlySpan<float> Shakes => _shakes;

    /// <summary>Creates the channels from their stored parts, checking that they line up.</summary>
    /// <param name="looks">Per boot clip, full motion then reduced: each frame's look channels.</param>
    /// <param name="jitter">Per Jitter-to-start route: each frame's jitter draws.</param>
    /// <param name="spin">Per Jitter-to-start route: each frame's tumble.</param>
    /// <param name="shakes">The shake table, its length a power of two.</param>
    /// <returns>The channels.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbOpening Create(float[][] looks, float[][] jitter, float[][] spin, float[] shakes)
    {
        ArgumentNullException.ThrowIfNull(looks);
        ArgumentNullException.ThrowIfNull(jitter);
        ArgumentNullException.ThrowIfNull(spin);
        ArgumentNullException.ThrowIfNull(shakes);
        bool lined = looks.Length == BootClips * 2 && looks.All(track => track.Length > 0 && track.Length % LookChannels == 0)
            && jitter.Length > 0 && spin.Length == jitter.Length
            && jitter.All(track => track.Length > 0 && track.Length % JitterChannels == 0)
            && spin.All(track => track.Length > 0 && track.Length % SpinChannels == 0)
            && shakes.Length > 0 && (shakes.Length & (shakes.Length - 1)) == 0;
        if (!lined)
        {
            throw new InvalidDataException("The orb's boot channels do not line up.");
        }

        return new OrbOpening(looks, jitter, spin, shakes);
    }

    /// <summary>Gets the stored frame at or before a time.</summary>
    /// <param name="seconds">The time into a clip.</param>
    /// <returns>The frame, from zero.</returns>
    internal static int Frame(double seconds) => Math.Max(0, (int)Math.Floor((seconds * FramesPerSecond) + 1e-6));

    /// <summary>Gets the orb's look at a time of a clip: a boot clip's stored look, or the orb at idle.</summary>
    /// <param name="clip">The clip.</param>
    /// <param name="reduced">Whether the reader prefers reduced motion.</param>
    /// <param name="seconds">The time into the clip.</param>
    /// <returns>The look.</returns>
    internal OrbLook Look(OrbClip clip, bool reduced, double seconds)
    {
        if (clip == OrbClip.Idle)
        {
            return OrbLook.Idle with { Still = reduced };
        }

        float[] track = _looks[((int)clip * 2) + (reduced ? 1 : 0)];
        int at = Math.Min(Frame(seconds), (track.Length / LookChannels) - 1) * LookChannels;
        return new OrbLook(track[at], track[at + 1], track[at + 2], track[at + 3], track[at + 4], track[at + 5], track[at + 6], reduced);
    }

    /// <summary>Gets a Jitter-to-start route's draws at a time of the clip; after its last stored frame, draws that move nothing.</summary>
    /// <param name="route">The route.</param>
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

    /// <summary>Gets the tumble a Jitter-to-start route has turned the orb by at a time of the clip.</summary>
    /// <param name="route">The route.</param>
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

    /// <summary>Gets one stored shake.</summary>
    /// <param name="index">Any index; it wraps around the table.</param>
    /// <returns>A centred draw in [-0.5, 0.5).</returns>
    internal double Shake(int index) => _shakes[index & (_shakes.Length - 1)];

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
