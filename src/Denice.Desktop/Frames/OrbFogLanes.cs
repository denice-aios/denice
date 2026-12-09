// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's stored lanes for one mode (<see cref="OrbFog"/>): each lane is one particle's whole trip from the core to the
/// crust, baked from the flow (<see cref="OrbFlow"/>), starting at its own frame of the idle ring and played again every
/// ring. A lane's places are stored as keyframes and routes, as the rigs' are: its place at every keyframe of the motion
/// graph that its trip passes (every <see cref="OrbGraph.KeyFrames"/> frames of the ring), exactly, and for each step
/// between two keyframes its weights over the fog's shared motions (<see cref="OrbBasis"/>). A place between keyframes is
/// the straight way between them plus the weighted sum of the shared motions there, each place four channels (x, y, z and
/// the ribbon's width) summed at once. Before its birth a lane holds its first place, after its landing its last.
/// </summary>
internal sealed class OrbFogLanes
{
    /// <summary>A place's channels: x, y and z in the orb's units before the fog's turn, and the ribbon's width there.</summary>
    internal const int Channels = 4;

    private readonly int[] _born;
    private readonly int[] _trip;
    private readonly int[] _strays;
    private readonly float[] _keys;
    private readonly float[] _weights;
    private readonly int[] _keyAt;
    private readonly float[] _landing;
    private readonly OrbBasis _basis;

    private OrbFogLanes(OrbBasis basis, int[] born, int[] trip, int[] strays, float[] keys, float[] weights, int[] keyAt)
    {
        _basis = basis;
        _born = born;
        _trip = trip;
        _strays = strays;
        _keys = keys;
        _weights = weights;
        _keyAt = keyAt;
        _landing = new float[born.Length * 3];
        Span<float> place = stackalloc float[Channels];
        for (int lane = 0; lane < born.Length; lane++)
        {
            Place(lane, trip[lane], place);
            float n = MathF.Sqrt((place[0] * place[0]) + (place[1] * place[1]) + (place[2] * place[2]));
            for (int axis = 0; axis < 3; axis++)
            {
                _landing[(lane * 3) + axis] = place[axis] / n;
            }
        }
    }

    /// <summary>Gets the lanes.</summary>
    internal int Count => _born.Length;

    /// <summary>Gets each lane's birth: its frame of the idle ring, from 0.</summary>
    internal ReadOnlySpan<int> Born => _born;

    /// <summary>Gets each lane's trip: the frames from its birth to its landing.</summary>
    internal ReadOnlySpan<int> Trip => _trip;

    /// <summary>Gets each lane's frame of its trip where it breaks away from its stream, or past its trip if it never does.</summary>
    internal ReadOnlySpan<int> Strays => _strays;

    /// <summary>Gets every lane's keyframe places, lane after lane, <see cref="Channels"/> each.</summary>
    internal ReadOnlySpan<float> Keys => _keys;

    /// <summary>Gets every step's weights, lane after lane: per step, per shared motion, <see cref="Channels"/> each.</summary>
    internal ReadOnlySpan<float> Weights => _weights;

    /// <summary>Gets the keyframes a trip passes, from the one at or before its birth to the one at or after its landing.</summary>
    /// <param name="born">The trip's birth, its frame of the idle ring.</param>
    /// <param name="trip">The trip's frames.</param>
    /// <returns>The keyframes.</returns>
    internal static int KeyCount(int born, int trip) => (((born % OrbGraph.KeyFrames) + trip + OrbGraph.KeyFrames - 1) / OrbGraph.KeyFrames) + 1;

    /// <summary>Creates a mode's lanes from their stored parts, checking that they line up.</summary>
    /// <param name="basis">The fog's shared motions, over the frames between two keyframes.</param>
    /// <param name="born">Each lane's birth.</param>
    /// <param name="trip">Each lane's trip.</param>
    /// <param name="strays">Each lane's break-away.</param>
    /// <param name="keys">Every lane's keyframe places.</param>
    /// <param name="weights">Every step's weights.</param>
    /// <returns>The lanes.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbFogLanes Create(OrbBasis basis, int[] born, int[] trip, int[] strays, float[] keys, float[] weights)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(born);
        ArgumentNullException.ThrowIfNull(trip);
        ArgumentNullException.ThrowIfNull(strays);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(weights);
        bool lined = born.Length > 0 && trip.Length == born.Length && strays.Length == born.Length && basis.Length == OrbGraph.KeyFrames - 1;
        var keyAt = new int[born.Length + 1];
        for (int lane = 0; lined && lane < born.Length; lane++)
        {
            lined = born[lane] >= 0 && born[lane] < OrbFog.RingFrames && trip[lane] > 0 && trip[lane] < OrbFog.Passes * OrbFog.RingFrames;
            keyAt[lane + 1] = keyAt[lane] + (lined ? KeyCount(born[lane], trip[lane]) : 0);
        }

        int steps = keyAt[^1] - born.Length;
        if (!lined || keys.Length != (long)keyAt[^1] * Channels || weights.Length != (long)steps * basis.Count * Channels)
        {
            throw new InvalidDataException("The orb's fog does not line up: its lanes, keyframes and weights disagree.");
        }

        return new OrbFogLanes(basis, born, trip, strays, keys, weights, keyAt);
    }

    /// <summary>
    /// Gets a lane's place at a frame of its trip: at a keyframe its stored place, between two the straight way between
    /// them plus the weighted sum of the shared motions, all four channels at once.
    /// </summary>
    /// <param name="lane">The lane.</param>
    /// <param name="frame">The frame of its trip, held to its birth and its landing.</param>
    /// <param name="place">The place: x, y, z and width.</param>
    internal void Place(int lane, long frame, Span<float> place) => MemoryMarshal.Cast<float, Vector4>(place)[0] = Place(lane, frame);

    /// <summary>Gets a lane's place at a frame of its trip, as <see cref="Place(int, long, Span{float})"/>.</summary>
    /// <param name="lane">The lane.</param>
    /// <param name="frame">The frame of its trip.</param>
    /// <returns>The place: x, y, z and width.</returns>
    internal Vector4 Place(int lane, long frame)
    {
        int f = (int)Math.Clamp(frame, 0, _trip[lane]);
        int g = (_born[lane] % OrbGraph.KeyFrames) + f;
        int step = g / OrbGraph.KeyFrames;
        int within = g % OrbGraph.KeyFrames;
        int key = _keyAt[lane] + step;
        ReadOnlySpan<Vector4> keys = MemoryMarshal.Cast<float, Vector4>(_keys);
        if (within == 0)
        {
            return keys[key];
        }

        int count = _basis.Count;
        ReadOnlySpan<Vector4> weights = MemoryMarshal.Cast<float, Vector4>(_weights).Slice((key - lane) * count, count);
        ReadOnlySpan<float> curves = _basis.Curves;
        Vector4 place = Vector4.Lerp(keys[key], keys[key + 1], (float)within / OrbGraph.KeyFrames);
        for (int curve = 0; curve < count; curve++)
        {
            place += weights[curve] * curves[(curve * _basis.Length) + within - 1];
        }

        return place;
    }

    /// <summary>Gets where a lane lands on the crust: its direction from the centre, before the fog's turn.</summary>
    /// <param name="lane">The lane.</param>
    /// <param name="direction">The direction, a unit vector: x, y and z.</param>
    internal void Landing(int lane, Span<double> direction)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            direction[axis] = _landing[(lane * 3) + axis];
        }
    }
}
