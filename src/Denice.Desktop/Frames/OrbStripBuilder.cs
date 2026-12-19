// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Builds feathered strips place by place (<see cref="Begin(in OrbSlices)"/>, <see cref="Put"/>, <see cref="End"/>), so whoever works a
/// strip's places out builds it in the same pass: each place's two vertices, one at each edge, are worked out as soon as
/// the place after it is given, and a strip is cut where it crosses a Degraded jerk's slices. Each finished strip (or
/// piece of one) is handed on to be kept: gathered for drawing (<see cref="OrbLines"/>), or held to be gathered later, in
/// order (<see cref="OrbStrips"/>), so many threads can build their own strips at once. Every buffer is kept from frame to
/// frame. Used by one thread at a time.
/// </summary>
internal abstract class OrbStripBuilder
{
    /// <summary>The vertices across a strip at each place: one at each edge.</summary>
    protected const int Across = 2;

    // A strip given with no jerk: it is never cut.
    private static readonly OrbSlices Whole = new(null, SKPoint.Empty, 1);

    private readonly SKPoint[] _piece;
    private readonly float[] _pieceWidths;
    private readonly SKColor[] _pieceColors;
    private readonly SKPoint[] _pieceEdges;
    private readonly SKColor[] _pieceEdgeColors;

    // The strip being given: its piece's places so far, the jerk's slices it is cut at (and whether they cut), and its last
    // place given (before any shove), with how far across the slices it lies, its slice and that slice's shove.
    private int _pieceCount;
    private OrbSlices _slices = Whole;
    private bool _cutting;
    private SKPoint _lastShove;
    private SKPoint _last;
    private float _lastWidth;
    private SKColor _lastColor;
    private double _lastAcross;
    private int _lastSlice;
    private int _cuts;

    /// <summary>Initializes a new instance of the <see cref="OrbStripBuilder"/> class, cutting a strip wherever it crosses.</summary>
    /// <param name="places">The most places along a strip, at least 2.</param>
    protected OrbStripBuilder(int places)
        : this(places, int.MaxValue)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OrbStripBuilder"/> class.</summary>
    /// <param name="places">The most places along a strip, at least 2.</param>
    /// <param name="mostCuts">The most cuts one strip takes: past them it crosses a slice edge without being cut.</param>
    protected OrbStripBuilder(int places, int mostCuts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(places, 2);
        ArgumentOutOfRangeException.ThrowIfNegative(mostCuts);
        MostPlaces = places;
        MostCuts = mostCuts;
        _piece = new SKPoint[places + 1];
        _pieceWidths = new float[places + 1];
        _pieceColors = new SKColor[places + 1];
        _pieceEdges = new SKPoint[(places + 1) * Across];
        _pieceEdgeColors = new SKColor[(places + 1) * Across];
    }

    /// <summary>Gets the most cuts any strip built here has taken, for the test that the caps are never reached.</summary>
    internal int MostCutsTaken { get; private set; }

    /// <summary>Gets the most places along a strip.</summary>
    protected int MostPlaces { get; }

    /// <summary>Gets the most cuts one strip takes, so the most pieces and places it can make are known when it is made.</summary>
    protected int MostCuts { get; }

    /// <summary>Begins a whole strip, never cut, given place by place (<see cref="Put"/>) and ended (<see cref="End"/>).</summary>
    internal void Begin() => Begin(Whole);

    /// <summary>
    /// Begins a strip, given place by place (<see cref="Put"/>) and ended (<see cref="End"/>): broken by a Degraded jerk's
    /// slices, cut where it crosses from one slice to another whose shove differs, each piece moved by its own slice's shove.
    /// </summary>
    /// <param name="slices">The jerk's slices.</param>
    internal void Begin(in OrbSlices slices)
    {
        _slices = slices;
        _cutting = slices.Cutting;
        _pieceCount = 0;
        _cuts = 0;
    }

    /// <summary>Gives the strip begun its next place: at most as many as the strips were made with.</summary>
    /// <param name="place">The place, in scene coordinates, before any shove.</param>
    /// <param name="halfWidth">The strip's half-width there.</param>
    /// <param name="color">The strip's colour and light along its middle there.</param>
    /// <remarks>
    /// A whole strip's place is only appended, inlined where it is given; a cut strip's place goes through
    /// <see cref="PutCutting"/>, kept out of line so the path every place takes stays small enough to inline (with both in
    /// one method, Degraded's frame measured slower).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Put(SKPoint place, float halfWidth, SKColor color)
    {
        if (!_cutting)
        {
            Append(place, halfWidth, color);
            return;
        }

        PutCutting(place, halfWidth, color);
    }

    /// <summary>Ends the strip begun, handing on its last piece; one place adds nothing.</summary>
    internal void End() => EndPiece();

    /// <summary>
    /// Adds one line (a strip of two places) broken by a Degraded jerk's slices: cut where it crosses from one slice to
    /// another whose shove differs, each piece moved by its own slice's shove.
    /// </summary>
    /// <param name="from">The line's start, in scene coordinates, before any shove.</param>
    /// <param name="to">The line's end, before any shove.</param>
    /// <param name="width">The line's width, in scene coordinates.</param>
    /// <param name="color">The line's colour and light along its middle.</param>
    /// <param name="slices">The jerk's slices.</param>
    internal void Add(SKPoint from, SKPoint to, float width, SKColor color, in OrbSlices slices)
    {
        Begin(slices);
        Put(from, width, color);
        Put(to, width, color);
        End();
    }

    /// <summary>Keeps one finished strip, or piece of one: at least 2 places, <see cref="Across"/> vertices each.</summary>
    /// <param name="edges">Its vertices, place by place, edge by edge.</param>
    /// <param name="colors">Their colours.</param>
    protected abstract void Keep(ReadOnlySpan<SKPoint> edges, ReadOnlySpan<SKColor> colors);

    /// <summary>The colour a share of the way from one colour to another.</summary>
    private static SKColor Mix(SKColor from, SKColor to, float t) => new(
        (byte)(from.Red + ((to.Red - from.Red) * t)),
        (byte)(from.Green + ((to.Green - from.Green) * t)),
        (byte)(from.Blue + ((to.Blue - from.Blue) * t)),
        (byte)(from.Alpha + ((to.Alpha - from.Alpha) * t)));

    /// <summary>Gives the strip begun, cut at a jerk's slices, its next place (<see cref="Put"/>).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void PutCutting(SKPoint place, float halfWidth, SKColor color)
    {
        // A place in the last place's slice is moved by the shove already looked up; only a place in another slice can be
        // cut from the last.
        double across = _slices.Across(place);
        int to = (int)Math.Floor(across);
        if (_pieceCount == 0 || to != _lastSlice)
        {
            if (_pieceCount > 0)
            {
                Cut(place, halfWidth, color, across, to);
            }

            _lastShove = _slices.Shove(to);
        }

        _last = place;
        _lastWidth = halfWidth;
        _lastColor = color;
        _lastAcross = across;
        _lastSlice = to;
        Append(place + _lastShove, halfWidth, color);
    }

    /// <summary>
    /// Cuts the strip where it crosses, from its last place to this one, from one slice to another whose shove differs: the
    /// piece ends on the edge between them, and the next piece starts on it. A strip that has taken its most cuts crosses
    /// the rest of the edges uncut.
    /// </summary>
    private void Cut(SKPoint place, float halfWidth, SKColor color, double across, int to)
    {
        int slice = _lastSlice;
        while (slice != to)
        {
            int step = to > slice ? 1 : -1;
            if (_cuts < MostCuts && _slices.Shove(slice) != _slices.Shove(slice + step))
            {
                _cuts++;
                MostCutsTaken = Math.Max(MostCutsTaken, _cuts);
                float t = (float)(((step > 0 ? slice + 1 : slice) - _lastAcross) / (across - _lastAcross));
                SKPoint edge = _last + new SKPoint((place.X - _last.X) * t, (place.Y - _last.Y) * t);
                float width = _lastWidth + ((halfWidth - _lastWidth) * t);
                SKColor mixed = Mix(_lastColor, color, t);
                Append(_slices.Shoved(edge, slice), width, mixed);
                EndPiece();
                _pieceCount = 0;
                Append(_slices.Shoved(edge, slice + step), width, mixed);
            }

            slice += step;
        }
    }

    /// <summary>Puts a place into the piece being gathered, and works out the vertices of the place before it.</summary>
    private void Append(SKPoint place, float halfWidth, SKColor color)
    {
        int at = _pieceCount;
        _piece[at] = place;
        _pieceWidths[at] = halfWidth;
        _pieceColors[at] = color;
        _pieceCount = at + 1;
        if (at > 0)
        {
            Widen(at - 1, Math.Max(0, at - 2), at);
        }
    }

    /// <summary>
    /// Works out a place's two vertices: widened across the strip's way there (the way from the place before to the place
    /// after); where the way has no length, the strip has no width.
    /// </summary>
    private void Widen(int place, int before, int after)
    {
        float dx = _piece[after].X - _piece[before].X;
        float dy = _piece[after].Y - _piece[before].Y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        float scale = length > 0 ? _pieceWidths[place] / length : 0;
        var normal = new SKPoint(-dy * scale, dx * scale);
        int v = place * Across;
        _pieceEdges[v] = _piece[place] - normal;
        _pieceEdges[v + 1] = _piece[place] + normal;
        _pieceEdgeColors[v] = _pieceColors[place];
        _pieceEdgeColors[v + 1] = _pieceColors[place];
    }

    /// <summary>Hands on the gathered piece as a strip, when it has a length.</summary>
    private void EndPiece()
    {
        int count = _pieceCount;
        if (count < 2)
        {
            return;
        }

        Widen(count - 1, count - 2, count - 1);
        Keep(_pieceEdges.AsSpan(0, count * Across), _pieceEdgeColors.AsSpan(0, count * Across));
    }
}
