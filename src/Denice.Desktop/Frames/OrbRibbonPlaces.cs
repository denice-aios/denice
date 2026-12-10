// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// Which of a ribbon's places it is drawn through: its corners and its ends, and no more of a straight run than its ends.
/// A fog ribbon has a place every few frames, but between its corners its path runs nearly straight and moves less than a
/// pixel or two a tick, so most places lie on the line between their neighbours and add vertices without adding anything
/// that shows. Walking from the first place, a run (<see cref="OrbRibbonRun"/>) goes on while each place stays within a
/// tolerance of the run's line, keeps going forward along it, and keeps its width; the place before the first that does
/// not ends the run and starts the next. A corner sharper than the tolerance is kept, so the ribbon's jagged path stays
/// as it is. The light and width between kept places are drawn straight, so the places given at once are few enough for
/// the ribbon's fading to stay smooth. The places are the particle's own, before the fog's
/// turn, so the choice is the same however the orb turns.
/// </summary>
internal static class OrbRibbonPlaces
{
    /// <summary>Picks the places a ribbon is drawn through.</summary>
    /// <param name="places">The ribbon's places, in order along it.</param>
    /// <param name="widths">The ribbon's width at each place.</param>
    /// <param name="tolerance">How far a place may lie off its run's line and still be left out, in the places' units.</param>
    /// <param name="kept">Receives the kept places' indexes, in order: room for every place.</param>
    /// <returns>How many places are kept: the first and the last always, and every one when there are 2 or fewer.</returns>
    internal static int Keep(ReadOnlySpan<Vector3> places, ReadOnlySpan<float> widths, float tolerance, Span<int> kept)
    {
        int kepts = 0;
        var walk = new Walk(tolerance);
        for (int place = 0; place < places.Length; place++)
        {
            int keep = walk.Next(place, places[place], widths[place]);
            if (keep >= 0)
            {
                kept[kepts++] = keep;
            }
        }

        if (places.Length > 1)
        {
            kept[kepts++] = places.Length - 1;
        }

        return kepts;
    }

    /// <summary>
    /// A walk along a ribbon's places, one at a time, choosing as it goes the places the ribbon is drawn through: so whoever
    /// walks them can use each place kept as it is found, in the same pass. Its last place, when it has more than one, is
    /// always kept as well.
    /// </summary>
    /// <param name="tolerance">How far a place may lie off its run's line and still be left out, in the places' units.</param>
    [StructLayout(LayoutKind.Auto)]
    internal struct Walk(float tolerance)
    {
        private OrbRibbonRun _run;
        private Vector3 _before;
        private float _beforeWidth;

        /// <summary>Takes the ribbon's next place.</summary>
        /// <param name="place">Which place, counted from the first.</param>
        /// <param name="at">Where it is.</param>
        /// <param name="width">Its width.</param>
        /// <returns>The place this one shows is kept: the first, or the one before this when its run ends there; or -1.</returns>
        internal int Next(int place, Vector3 at, float width)
        {
            int keep = -1;
            if (place == 0)
            {
                keep = 0;
            }
            else if (place == 1)
            {
                _run = new OrbRibbonRun(_before, at, _beforeWidth, tolerance);
            }
            else if (!_run.Takes(at, width))
            {
                keep = place - 1;
                _run = new OrbRibbonRun(_before, at, _beforeWidth, tolerance);
            }

            _before = at;
            _beforeWidth = width;
            return keep;
        }
    }
}
