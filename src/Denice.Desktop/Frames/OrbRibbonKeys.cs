// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// The places each fog ribbon is drawn through (<see cref="OrbRibbonPlaces"/>), kept from frame to frame so a frame
/// chooses only among its newest places. A particle's path is cut at every <see cref="Block"/>th tick of the frame clock.
/// A whole block's places are chosen walking back from its newest, so the choice depends only on its own places and the
/// tolerance, and once made it never changes; the newest block, still growing, is chosen walking forward from its first
/// place, one new place at a time, so it too depends only on its own places. Within the feeding heart's reach every
/// <see cref="HeartEvery"/>th place is kept as well, so the heart's swell stays smooth along a ribbon. A jump of the clock,
/// a new tolerance or a particle's new life chooses again from the start, so the choice at a tick is the same however the
/// frames before it went. A place is a key when its tick's bit is set; each particle's bits are a ring of the last 64
/// ticks. Used by one thread at a time.
/// </summary>
internal sealed class OrbRibbonKeys
{
    /// <summary>The ticks between the cuts in every path: the longest straight run a ribbon is drawn as.</summary>
    internal const int Block = 12;

    /// <summary>Within the heart's reach, every this many ticks' place is kept.</summary>
    internal const int HeartEvery = 3;

    private const int Ring = 64;
    private readonly ulong[] _keys = new ulong[OrbFlow.Count];

    // The newest block's run: the tick of its first place, and the newest tick taken into it.
    private readonly long[] _runFrom = new long[OrbFlow.Count];
    private readonly long[] _taken = new long[OrbFlow.Count];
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
        long newest = tick / Block * Block;
        for (int particle = 0; particle < OrbFlow.Count; particle++)
        {
            if (!flow.Alive(particle))
            {
                continue;
            }

            for (long block = from / Block; block < tick / Block; block++)
            {
                Choose(flow, particle, Math.Max(block * Block, oldest), (block + 1) * Block, tolerance);
            }

            // Born since the newest block's run last took a place: that place is gone, so the run starts again.
            long born = tick - Math.Min(tick, (long)Math.Round(flow.Age(particle) / OrbFlow.TickSeconds));
            bool fresh = again || _runFrom[particle] != newest || _taken[particle] > tick || born > _taken[particle];
            Grow(flow, particle, newest, fresh ? newest : _taken[particle], tick, tolerance);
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

    private static Vector3 Place(ReadOnlySpan<float> places, int particle, long tick, out float width)
    {
        int at = ((particle * OrbFlow.Trail) + (int)(tick % OrbFlow.Trail)) * 4;
        width = places[at + 3];
        return new Vector3(places[at], places[at + 1], places[at + 2]);
    }

    /// <summary>Whether a place is kept for the heart: every <see cref="HeartEvery"/>th tick, within its reach.</summary>
    private bool Heart(long tick, Vector3 place) => tick % HeartEvery == 0 && place.LengthSquared() < _heartReach;

    /// <summary>Chooses the keys among a whole block's places, from its newest tick back to its oldest still kept.</summary>
    private void Choose(OrbFlow flow, int particle, long oldest, long newest, float tolerance)
    {
        ReadOnlySpan<float> places = flow.Places;
        int count = (int)(newest - oldest + 1);
        ulong keys = _keys[particle];
        for (int at = 0; at < count; at++)
        {
            long tick = newest - at;
            _places[at] = Place(places, particle, tick, out _widths[at]);
            keys &= ~Bit(tick);
            keys |= Heart(tick, _places[at]) ? Bit(tick) : 0;
        }

        int kept = OrbRibbonPlaces.Keep(_places.AsSpan(0, count), _widths.AsSpan(0, count), tolerance, _kept);
        for (int at = 0; at < kept; at++)
        {
            keys |= Bit(newest - _kept[at]);
        }

        _keys[particle] = keys;
    }

    /// <summary>
    /// Grows the newest block's run, from its first place, by the places after the last it took up to the head: a place that
    /// leaves the run keeps the place before it and starts the next run there, and a place kept for the heart starts the
    /// next run itself.
    /// </summary>
    private void Grow(OrbFlow flow, int particle, long first, long taken, long head, float tolerance)
    {
        ReadOnlySpan<float> places = flow.Places;
        ulong keys = _keys[particle];
        if (taken == first)
        {
            _runFrom[particle] = first;
            keys |= Bit(first);
        }

        // The run starts at the newest key it has taken.
        long start = taken;
        while ((keys & Bit(start)) == 0)
        {
            start--;
        }

        OrbRibbonRun run = default;
        bool running = false;
        for (long tick = taken + 1; tick <= head; tick++)
        {
            Vector3 place = Place(places, particle, tick, out float width);
            keys &= ~Bit(tick);
            if (tick > start + 1)
            {
                if (!running)
                {
                    run = new OrbRibbonRun(Place(places, particle, start, out float startWidth), Place(places, particle, start + 1, out _), startWidth, tolerance);
                    run.From(Place(places, particle, tick - 1, out _));
                    running = true;
                }

                if (!run.Takes(place, width))
                {
                    start = tick - 1;
                    keys |= Bit(start);
                    run = new OrbRibbonRun(Place(places, particle, start, out float startWidth), place, startWidth, tolerance);
                }
            }

            if (Heart(tick, place))
            {
                keys |= Bit(tick);
                start = tick;
                running = false;
            }
        }

        _taken[particle] = head;
        _keys[particle] = keys;
    }
}
