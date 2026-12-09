// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// Which of a ribbon's places it is drawn through: its corners and its ends, and no more of a straight run than its ends.
/// A fog particle keeps a place every tick, but between its corners its path runs nearly straight and moves less than a
/// pixel or two a tick, so most places lie on the line between their neighbours and add vertices without adding anything
/// that shows. Walking from the first place, a run (<see cref="OrbRibbonRun"/>) goes on while each place stays within a
/// tolerance of the run's line, keeps going forward along it, and keeps its width; the place before the first that does
/// not ends the run and starts the next. A corner sharper than the tolerance is kept, so the ribbon's jagged path stays
/// as it is. The light and width between kept places are drawn straight, so the places given at once are few enough for
/// the ribbon's fading to stay smooth (<see cref="OrbRibbonKeys"/>). The places are the particle's own, before the fog's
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
        int count = places.Length;
        if (count <= 2)
        {
            return All(count, kept);
        }

        int kepts = 0;
        kept[kepts++] = 0;
        var run = new OrbRibbonRun(places[0], places[1], widths[0], tolerance);
        for (int place = 2; place < count; place++)
        {
            if (!run.Takes(places[place], widths[place]))
            {
                kept[kepts++] = place - 1;
                run = new OrbRibbonRun(places[place - 1], places[place], widths[place - 1], tolerance);
            }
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
}
