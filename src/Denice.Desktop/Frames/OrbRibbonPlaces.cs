// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// Which of a ribbon's places it is drawn through: its corners and its ends, and no more of a straight run than its ends.
/// A fog particle keeps a place every tick, but between its corners its path runs nearly straight and moves less than a
/// pixel or two a tick, so most places lie on the line between their neighbours and add vertices without adding anything
/// that shows. Walking from the ribbon's head, a run goes on while each place stays within a tolerance of the run's line
/// (the run's first place to its second), keeps going forward along it, keeps its width within <see cref="WidthChange"/>
/// of the run's first, and has not reached <see cref="LongestRun"/> places; the place before the first that does not ends
/// the run and starts the next. A corner sharper than the tolerance is kept, so the ribbon's jagged path stays as it is;
/// the light and width between kept places are drawn straight, so a run is kept short enough for the ribbon's fading to
/// stay smooth. The places are the particle's own, before the fog's turn, so the choice is the same however the orb turns.
/// </summary>
internal static class OrbRibbonPlaces
{
    /// <summary>The most places one run spans, its ends included, so the fading light along it stays smooth.</summary>
    internal const int LongestRun = 12;

    /// <summary>How much a place's width may differ from its run's first, as a share of the wider, and still be left out.</summary>
    internal const float WidthChange = 0.2f;

    /// <summary>Picks the places a ribbon is drawn through.</summary>
    /// <param name="places">The ribbon's places, head first.</param>
    /// <param name="widths">The ribbon's width at each place.</param>
    /// <param name="tolerance">How far a place may lie off its run's line and still be left out, in the places' units.</param>
    /// <param name="kept">Receives the kept places' indexes, head first: room for every place.</param>
    /// <returns>How many places are kept: the first and the last always, and every one when there are 2 or fewer.</returns>
    internal static int Keep(ReadOnlySpan<Vector3> places, ReadOnlySpan<float> widths, float tolerance, Span<int> kept)
    {
        int count = places.Length;
        if (count <= 2)
        {
            return All(count, kept);
        }

        int kepts = 0;
        int start = 0;
        kept[kepts++] = 0;
        var line = new Line(places[0], places[1]);
        float along = line.Along(places[1]);
        for (int place = 2; place < count; place++)
        {
            Vector3 at = places[place];
            float ahead = line.Along(at);
            bool inRun = place - start < LongestRun
                && line.Off(at) <= tolerance
                && ahead >= along - tolerance
                && MathF.Abs(widths[place] - widths[start]) <= WidthChange * MathF.Max(widths[place], widths[start]);
            if (inRun)
            {
                along = ahead;
                continue;
            }

            start = place - 1;
            kept[kepts++] = start;
            line = new Line(places[start], at);
            along = line.Along(at);
        }

        kept[kepts++] = count - 1;
        return kepts;
    }

    /// <summary>Keeps every place: when nothing may be left out.</summary>
    /// <param name="count">The ribbon's places.</param>
    /// <param name="kept">Receives every place's index, head first.</param>
    /// <returns>The count.</returns>
    internal static int All(int count, Span<int> kept)
    {
        for (int place = 0; place < count; place++)
        {
            kept[place] = place;
        }

        return count;
    }

    /// <summary>A run's line: through its first place, along the way to its second (or nowhere, when they meet).</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Line
    {
        private readonly Vector3 _from;
        private readonly Vector3 _way;

        internal Line(Vector3 from, Vector3 to)
        {
            _from = from;
            float length = Vector3.Distance(from, to);
            _way = length > 0 ? (to - from) / length : Vector3.Zero;
        }

        /// <summary>How far a place lies along the line from its first place.</summary>
        internal float Along(Vector3 place) => Vector3.Dot(place - _from, _way);

        /// <summary>How far a place lies off the line: from its first place, when the line has no way.</summary>
        internal float Off(Vector3 place) =>
            _way == Vector3.Zero ? Vector3.Distance(place, _from) : Vector3.Cross(place - _from, _way).Length();
    }
}
