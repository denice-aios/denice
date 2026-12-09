// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's stored motion for one mode (the base design or the faster one), baked ahead of time (<see cref="OrbFogBake"/>)
/// and played on the idle ring's keyframes (<see cref="OrbFog"/>). The particles are interchangeable, so the fog's pose
/// repeats every ring of <see cref="RingFrames"/> frames while its light keeps flowing outward: each lane is one particle's
/// whole trip from the core to the crust, born at its own frame of the ring, and a new particle sets out along it at that
/// frame of every ring, so the one behind takes each one's place. A lane is stored as its knots, the particle's place and
/// width every <see cref="KnotFrames"/> frames from its birth, on the keyframes' grid (every keyframe falls on a knot); a
/// frame between knots lies on the straight way between them. Every lane's knots are 16-bit steps of one scale: x, y, z
/// and the width for each knot. In the file each knot after a lane's first is the 8-bit change from the one before, in
/// steps of the lane's own size. Each ring frame also has the core's push, how many particles set out around then.
/// </summary>
internal sealed class OrbFogLanes
{
    /// <summary>The frames between a lane's knots: every keyframe falls on one.</summary>
    internal const int KnotFrames = 2;

    /// <summary>The frames of the idle ring, after which the fog's pose repeats.</summary>
    internal const int RingFrames = OrbMotionBake.IdleKeys * OrbGraph.KeyFrames;

    /// <summary>The numbers stored for each knot: x, y, z and the width.</summary>
    internal const int Channels = 4;

    private readonly short[] _knots;
    private readonly int[] _start;
    private readonly int[] _length;
    private readonly int[] _birth;
    private readonly int[] _stray;
    private readonly short[] _step;
    private readonly float[] _push;
    private readonly float[] _landing;

    private OrbFogLanes(float scale, short[] knots, int[] length, int[] birth, int[] stray, short[] step, float[] push)
    {
        Scale = scale;
        _knots = knots;
        _length = length;
        _birth = birth;
        _stray = stray;
        _step = step;
        _push = push;
        _start = new int[length.Length];
        _landing = new float[length.Length * 3];
        int at = 0;
        for (int lane = 0; lane < length.Length; lane++)
        {
            _start[lane] = at;
            at += length[lane];
            int last = (at - 1) * Channels;
            float x = knots[last];
            float y = knots[last + 1];
            float z = knots[last + 2];
            float n = MathF.Max(1e-6f, MathF.Sqrt((x * x) + (y * y) + (z * z)));
            _landing[lane * 3] = x / n;
            _landing[(lane * 3) + 1] = y / n;
            _landing[(lane * 3) + 2] = z / n;
            MostAlive += ((length[lane] - 1) * KnotFrames / RingFrames) + 1;
        }
    }

    /// <summary>Gets one 16-bit step's size, in the orb's units.</summary>
    internal float Scale { get; }

    /// <summary>Gets the lanes.</summary>
    internal int Count => _length.Length;

    /// <summary>Gets the most particles the lanes can hold at once: every lane full.</summary>
    internal int MostAlive { get; }

    /// <summary>Gets every lane's knots, lane after lane: x, y, z and the width for each, in steps of <see cref="Scale"/>.</summary>
    internal ReadOnlySpan<short> Knots => _knots;

    /// <summary>Gets each lane's knots.</summary>
    internal ReadOnlySpan<int> Lengths => _length;

    /// <summary>Gets each lane's frame of the ring at which its particles set out.</summary>
    internal ReadOnlySpan<int> Births => _birth;

    /// <summary>Gets each lane's first knot on which its particle has broken away from its stream, or -1 if it never does.</summary>
    internal ReadOnlySpan<int> Strays => _stray;

    /// <summary>Gets each lane's 8-bit step in the file, in 16-bit steps.</summary>
    internal ReadOnlySpan<short> Steps => _step;

    /// <summary>Gets the core's push at each frame of the ring: 1 on average.</summary>
    internal ReadOnlySpan<float> Push => _push;

    /// <summary>
    /// Stores lanes from their knots: each lane's knots made 16-bit steps of the scale every lane's largest half fills, then each
    /// knot after the first kept as near as the lane's 8-bit changes reach, so the file holds exactly what is played.
    /// </summary>
    /// <param name="knots">Each lane's knots: x, y, z and the width for each.</param>
    /// <param name="births">Each lane's birth frame in the ring, on a knot.</param>
    /// <param name="strays">Each lane's first stray knot, or -1.</param>
    /// <param name="push">The core's push at each frame of the ring.</param>
    /// <returns>The lanes.</returns>
    internal static OrbFogLanes Of(IReadOnlyList<double[]> knots, int[] births, int[] strays, float[] push)
    {
        ArgumentNullException.ThrowIfNull(knots);

        // Half the 16-bit range, so a lane's 8-bit changes, which may land up to half a step past a knot, never pass its end.
        float scale = OrbPacked.ScaleOf([.. knots.SelectMany(lane => lane)], OrbPacked.Wide / 2);
        var steps = new short[knots.Count];
        var lengths = new int[knots.Count];
        var stored = new List<short>();
        for (int lane = 0; lane < knots.Count; lane++)
        {
            short[] wide = OrbPacked.ToWide(knots[lane], scale);
            lengths[lane] = wide.Length / Channels;
            steps[lane] = Narrowed(wide);
            stored.AddRange(wide);
        }

        return Create(scale, [.. stored], lengths, births, strays, steps, push);
    }

    /// <summary>Creates lanes from their stored parts, checking that they line up.</summary>
    /// <param name="scale">One 16-bit step's size.</param>
    /// <param name="knots">Every lane's knots.</param>
    /// <param name="lengths">Each lane's knots.</param>
    /// <param name="births">Each lane's birth frame.</param>
    /// <param name="strays">Each lane's first stray knot, or -1.</param>
    /// <param name="steps">Each lane's 8-bit step.</param>
    /// <param name="push">The core's push at each ring frame.</param>
    /// <returns>The lanes.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbFogLanes Create(float scale, short[] knots, int[] lengths, int[] births, int[] strays, short[] steps, float[] push)
    {
        ArgumentNullException.ThrowIfNull(knots);
        ArgumentNullException.ThrowIfNull(lengths);
        ArgumentNullException.ThrowIfNull(births);
        ArgumentNullException.ThrowIfNull(strays);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(push);
        int lanes = lengths.Length;
        bool lined = lanes > 0 && births.Length == lanes && strays.Length == lanes && steps.Length == lanes && push.Length == RingFrames
            && float.IsFinite(scale) && scale > 0 && lengths.All(length => length >= 2) && knots.Length == lengths.Sum(length => (long)length) * Channels
            && births.All(birth => birth >= 0 && birth < RingFrames && birth % KnotFrames == 0)
            && strays.Select((stray, lane) => stray >= -1 && stray < lengths[lane]).All(fits => fits) && steps.All(step => step > 0);
        return lined ? new OrbFogLanes(scale, knots, lengths, births, strays, steps, push) : throw new InvalidDataException("The orb's fog lanes do not line up: their knots, births and push disagree.");
    }

    /// <summary>Reads lanes from the file's form: each lane's first knot, then its 8-bit changes.</summary>
    /// <param name="scale">One 16-bit step's size.</param>
    /// <param name="lengths">Each lane's knots.</param>
    /// <param name="births">Each lane's birth frame.</param>
    /// <param name="strays">Each lane's first stray knot, or -1.</param>
    /// <param name="steps">Each lane's 8-bit step.</param>
    /// <param name="firsts">Each lane's first knot.</param>
    /// <param name="changes">Each lane's changes from knot to knot.</param>
    /// <param name="push">The core's push at each ring frame.</param>
    /// <returns>The lanes.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbFogLanes FromChanges(float scale, int[] lengths, int[] births, int[] strays, short[] steps, short[] firsts, sbyte[] changes, float[] push)
    {
        ArgumentNullException.ThrowIfNull(lengths);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(firsts);
        ArgumentNullException.ThrowIfNull(changes);
        long total = lengths.Sum(length => (long)Math.Max(0, length));
        if (firsts.Length != lengths.Length * Channels || changes.Length != (total - lengths.Length) * Channels || steps.Length != lengths.Length)
        {
            throw new InvalidDataException("The orb's fog lanes do not line up: their knots and changes disagree.");
        }

        var knots = new short[total * Channels];
        int knot = 0;
        int change = 0;
        for (int lane = 0; lane < lengths.Length; lane++)
        {
            for (int channel = 0; channel < Channels; channel++)
            {
                knots[(knot * Channels) + channel] = firsts[(lane * Channels) + channel];
            }

            for (int at = 1; at < lengths[lane]; at++, change += Channels)
            {
                int to = (knot + at) * Channels;
                for (int channel = 0; channel < Channels; channel++)
                {
                    knots[to + channel] = (short)Math.Clamp(knots[to - Channels + channel] + (steps[lane] * changes[change + channel]), short.MinValue, short.MaxValue);
                }
            }

            knot += lengths[lane];
        }

        return Create(scale, knots, lengths, births, strays, steps, push);
    }

    /// <summary>Gets each lane's first knot, as the file stores it.</summary>
    /// <returns>x, y, z and the width of each lane's first knot.</returns>
    internal short[] Firsts()
    {
        var firsts = new short[Count * Channels];
        for (int lane = 0; lane < Count; lane++)
        {
            _knots.AsSpan(_start[lane] * Channels, Channels).CopyTo(firsts.AsSpan(lane * Channels));
        }

        return firsts;
    }

    /// <summary>Gets each lane's changes from knot to knot, as the file stores them: 8-bit steps of the lane's size.</summary>
    /// <returns>The changes.</returns>
    internal sbyte[] Changes()
    {
        var changes = new sbyte[((_knots.Length / Channels) - Count) * Channels];
        int change = 0;
        for (int lane = 0; lane < Count; lane++)
        {
            for (int at = (_start[lane] + 1) * Channels; at < (_start[lane] + _length[lane]) * Channels; at++)
            {
                changes[change++] = (sbyte)((_knots[at] - _knots[at - Channels]) / _step[lane]);
            }
        }

        return changes;
    }

    /// <summary>Gets the first knot of a lane, its index among every lane's knots.</summary>
    /// <param name="lane">The lane.</param>
    /// <returns>The knot's index.</returns>
    internal int Start(int lane) => _start[lane];

    /// <summary>Gets the age, in frames, at which a lane's particle reaches the crust and is taken in.</summary>
    /// <param name="lane">The lane.</param>
    /// <returns>The frames from its birth.</returns>
    internal int TakenAge(int lane) => (_length[lane] - 1) * KnotFrames;

    /// <summary>Gets where a lane's particle is taken in: its direction from the centre, a unit vector.</summary>
    /// <param name="lane">The lane.</param>
    /// <returns>x, y and z.</returns>
    internal ReadOnlySpan<float> Landing(int lane) => _landing.AsSpan(lane * 3, 3);

    /// <summary>
    /// Makes the lane's 16-bit knots fit its 8-bit changes: the smallest step whose 8 bits reach every change, then each
    /// knot moved to where the changes reach, never further from it than half a step, so no error gathers along the lane.
    /// </summary>
    private static short Narrowed(short[] wide)
    {
        int largest = 1;
        for (int at = Channels; at < wide.Length; at++)
        {
            largest = Math.Max(largest, Math.Abs(wide[at] - wide[at - Channels]));
        }

        int step = (largest + OrbPacked.Narrow - 1) / OrbPacked.Narrow;
        int[] reached = [.. wide[..Channels].Select(value => (int)value)];
        for (int at = Channels; at < wide.Length; at++)
        {
            int channel = at % Channels;
            int change = Math.Clamp((int)Math.Round((wide[at] - reached[channel]) / (double)step), -OrbPacked.Narrow, OrbPacked.Narrow);
            reached[channel] += change * step;
            wide[at] = (short)Math.Clamp(reached[channel], short.MinValue, short.MaxValue);
        }

        return (short)step;
    }
}
