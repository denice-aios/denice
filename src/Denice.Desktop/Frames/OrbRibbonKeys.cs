// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// The places each fog ribbon is drawn through (<see cref="OrbRibbonPlaces"/>), kept from frame to frame so a frame
/// chooses only among its newest places. A particle's path is cut at every <see cref="Block"/>th tick of the frame clock,
/// and each block's places are chosen walking back from its newest, so a block's choice depends only on its own places and
/// the tolerance: once a block is whole it never changes, and a frame chooses again only in the blocks its new ticks reach
/// (the newest, still growing). Within the feeding heart's reach every <see cref="HeartEvery"/>th place is kept too, so
/// the heart's swell stays smooth along a ribbon. A jump of the clock, or a new tolerance, chooses again in every block, so
/// the choice at a tick is the same however the frames before it went. A place is a key when its tick's bit is set; each
/// particle's bits are a ring of the last 64 ticks. Used by one thread at a time.
/// </summary>
internal sealed class OrbRibbonKeys
{
    /// <summary>The ticks between the cuts in every path: the longest straight run a ribbon is drawn as.</summary>
    internal const int Block = 12;

    /// <summary>Within the heart's reach, every this many ticks' place is kept.</summary>
    internal const int HeartEvery = 3;

    private const int Ring = 64;
    private readonly ulong[] _keys = new ulong[OrbFlow.Count];
    private readonly Vector3[] _places = new Vector3[Block + 1];
    private readonly float[] _widths = new float[Block + 1];
    private readonly int[] _kept = new int[Block + 1];
    private readonly double _heartReach;
    private long _tick = long.MinValue;
    private float _tolerance = float.NaN;

    private OrbRibbonKeys(double heartReach) => _heartReach = heartReach * heartReach;

    /// <summary>Creates the keys, none chosen yet.</summary>
    /// <param name="heartReach">The farthest from the centre the feeding heart reaches, in the orb's units.</param>
    /// <returns>The keys.</returns>
    internal static OrbRibbonKeys Create(double heartReach)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(heartReach);
        return new OrbRibbonKeys(heartReach);
    }

    /// <summary>
    /// Chooses the keys among the places the flow kept since the last update: in every block, after a jump of its clock or
    /// a new tolerance.
    /// </summary>
    /// <param name="flow">The flow, at the frame's tick.</param>
    /// <param name="tolerance">How far a ribbon may pass from a place it leaves out, in the orb's units.</param>
    internal void Update(OrbFlow flow, float tolerance)
    {
        ArgumentNullException.ThrowIfNull(flow);
        long tick = flow.Tick;
        bool same = tolerance.Equals(_tolerance);
        if (tick == _tick && same)
        {
            return;
        }

        long oldest = Math.Max(0, tick - OrbFlow.Trail + 1);
        bool again = _tick == long.MinValue || tick < _tick || !same;
        long from = again ? oldest : Math.Max(_tick, oldest);
        for (int particle = 0; particle < OrbFlow.Count; particle++)
        {
            if (!flow.Alive(particle))
            {
                continue;
            }

            for (long block = from / Block; block <= tick / Block; block++)
            {
                Choose(flow, particle, Math.Max(block * Block, oldest), Math.Min((block + 1) * Block, tick), tolerance);
            }
        }

        _tick = tick;
        _tolerance = tolerance;
    }

    /// <summary>
    /// Gets the places a particle's ribbon is drawn through, among its newest: its head, its keys and its last place.
    /// </summary>
    /// <param name="particle">The particle.</param>
    /// <param name="tick">The tick of its head, the flow's.</param>
    /// <param name="count">The places the ribbon reaches back, its head included: 2 to <see cref="OrbFlow.Trail"/>.</param>
    /// <param name="kept">Receives how many ticks back from its head each drawn place is, head first.</param>
    /// <returns>How many places are drawn.</returns>
    internal int Places(int particle, long tick, int count, Span<int> kept)
    {
        // Turned so the head's bit is the highest and each place back the next lower; the head and the last place are kept.
        ulong turned = BitOperations.RotateLeft(_keys[particle], (Ring - 1) - (int)(tick & (Ring - 1)));
        ulong between = count > 2 ? turned & ((ulong.MaxValue << (Ring + 2 - count)) >> 1) & (ulong.MaxValue >> 1) : 0;
        int kepts = 0;
        kept[kepts++] = 0;
        while (between != 0)
        {
            int back = BitOperations.LeadingZeroCount(between);
            kept[kepts++] = back;
            between &= ~(1UL << (Ring - 1 - back));
        }

        kept[kepts++] = count - 1;
        return kepts;
    }

    private static ulong Bit(long tick) => 1UL << (int)(tick & (Ring - 1));

    /// <summary>Chooses the keys among a block's places, from its newest tick back to its oldest still kept.</summary>
    private void Choose(OrbFlow flow, int particle, long oldest, long newest, float tolerance)
    {
        ReadOnlySpan<float> places = flow.Places;
        int count = (int)(newest - oldest + 1);
        int first = particle * OrbFlow.Trail;
        ulong keys = _keys[particle];
        int slot = (int)(newest % OrbFlow.Trail);
        int heart = (int)(newest % HeartEvery);
        for (int at = 0; at < count; at++)
        {
            long tick = newest - at;
            int from = (first + slot) * 4;
            _places[at] = new Vector3(places[from], places[from + 1], places[from + 2]);
            _widths[at] = places[from + 3];
            keys &= ~Bit(tick);
            if (heart == 0 && _places[at].LengthSquared() < _heartReach)
            {
                keys |= Bit(tick);
            }

            slot = slot == 0 ? OrbFlow.Trail - 1 : slot - 1;
            heart = heart == 0 ? HeartEvery - 1 : heart - 1;
        }

        int kept = OrbRibbonPlaces.Keep(_places.AsSpan(0, count), _widths.AsSpan(0, count), tolerance, _kept);
        for (int at = 0; at < kept; at++)
        {
            keys |= Bit(newest - _kept[at]);
        }

        _keys[particle] = keys;
    }
}
