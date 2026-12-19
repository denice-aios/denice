// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// One straight run of a ribbon's places (<see cref="OrbRibbonPlaces"/>): its line, through its first place along the way
/// to its second (or nowhere, when they meet), its first place's width, and how far along it the last place taken lies.
/// A place is taken while it stays within the tolerance of the line, keeps going forward along it, and keeps its width
/// within <see cref="WidthChange"/> of the run's first.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct OrbRibbonRun
{
    /// <summary>How much a place's width may differ from its run's first, as a share of the wider, and still be left out.</summary>
    internal const float WidthChange = 0.2f;

    private readonly Vector3 _from;
    private readonly Vector3 _way;
    private readonly float _width;
    private readonly float _tolerance;
    private float _along;

    /// <summary>Initializes a new instance of the <see cref="OrbRibbonRun"/> struct: a run from a place through the next.</summary>
    /// <param name="from">The run's first place.</param>
    /// <param name="next">The place after it, the run's second.</param>
    /// <param name="width">The first place's width.</param>
    /// <param name="tolerance">How far a place may lie off the line and still be taken, in the places' units.</param>
    internal OrbRibbonRun(Vector3 from, Vector3 next, float width, float tolerance)
    {
        _from = from;
        float length = Vector3.Distance(from, next);
        _way = length > 0 ? (next - from) / length : Vector3.Zero;
        _width = width;
        _tolerance = tolerance;
        _along = Vector3.Dot(next - from, _way);
    }

    /// <summary>Goes on from a place already taken, as the last.</summary>
    /// <param name="last">The last place taken.</param>
    internal void From(Vector3 last) => _along = Vector3.Dot(last - _from, _way);

    /// <summary>Takes the next place, if it continues the run.</summary>
    /// <param name="place">The place.</param>
    /// <param name="width">Its width.</param>
    /// <returns>Whether it continues the run; if not, the place before it ends the run.</returns>
    internal bool Takes(Vector3 place, float width)
    {
        Vector3 off = place - _from;
        float ahead = Vector3.Dot(off, _way);
        float aside = _way == Vector3.Zero ? off.LengthSquared() : Vector3.Cross(off, _way).LengthSquared();
        if (aside > _tolerance * _tolerance || ahead < _along - _tolerance || MathF.Abs(width - _width) > WidthChange * MathF.Max(width, _width))
        {
            return false;
        }

        _along = ahead;
        return true;
    }
}
