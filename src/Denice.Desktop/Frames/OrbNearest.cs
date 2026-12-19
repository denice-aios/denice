// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// The one search the orb makes once, at its start, for its fixed ties: the points nearest a place, nearest first, ties kept
/// in the points' order. The crust's links, the rigs' secondary control points and every point's ties to its rig
/// (<see cref="OrbSkin"/>) all use it.
/// </summary>
internal static class OrbNearest
{
    /// <summary>Finds the points nearest a place, as many as <paramref name="found"/> holds, nearest first.</summary>
    /// <typeparam name="T">The points' number type.</typeparam>
    /// <param name="points">The points: x, y and z for each.</param>
    /// <param name="x">The place's x.</param>
    /// <param name="y">The place's y.</param>
    /// <param name="z">The place's z.</param>
    /// <param name="skip">A point never found, such as the place's own, or -1.</param>
    /// <param name="found">The nearest points' indexes, nearest first.</param>
    /// <param name="distance">Each found point's squared distance from the place.</param>
    internal static void Find<T>(ReadOnlySpan<T> points, double x, double y, double z, int skip, Span<int> found, Span<double> distance)
        where T : INumberBase<T>
    {
        found.Fill(-1);
        distance.Fill(double.MaxValue);
        int count = points.Length / 3;
        for (int point = 0; point < count; point++)
        {
            if (point == skip)
            {
                continue;
            }

            double dx = x - double.CreateTruncating(points[point * 3]);
            double dy = y - double.CreateTruncating(points[(point * 3) + 1]);
            double dz = z - double.CreateTruncating(points[(point * 3) + 2]);
            double away = (dx * dx) + (dy * dy) + (dz * dz);
            if (away >= distance[^1])
            {
                continue;
            }

            for (int rank = 0; rank < found.Length; rank++)
            {
                if (away < distance[rank])
                {
                    for (int later = found.Length - 1; later > rank; later--)
                    {
                        distance[later] = distance[later - 1];
                        found[later] = found[later - 1];
                    }

                    distance[rank] = away;
                    found[rank] = point;
                    break;
                }
            }
        }
    }
}
