// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.CompilerServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// A rig's motion spread through the space of its layer, so anything of the layer can be carried by the rig's routes: the
/// fog's strings by the core rig's (each route a small offset on the layer's control points, so the fog's one set of lanes
/// is not the same twice as the walk draws new routes, and its 1.67 s ring no longer shows), the crust's geographic shapes
/// by the shell rig's. A coarse lattice over the layer's space ties each of its nodes once to its nearest primary control
/// points, nearer ones weighing more; each frame the nodes take the rig's displacement, and a place's displacement is the
/// lattice's, smoothly between its nodes (trilinear), so neighbouring places move together and a string never kinks.
/// Every buffer is kept from frame to frame. Its lattice is taken by one thread at a time; places are moved by any number
/// of threads at once, each with its own <see cref="Scratch"/>, once the frame's lattice is taken.
/// </summary>
internal sealed class OrbRigField
{
    private const int Nodes = 9;
    private const int Ties = 3;

    // The steps through _node from a node to the next along x, y and z.
    private const int CornerZ = 3;
    private const int CornerY = Nodes * CornerZ;
    private const int CornerX = Nodes * CornerY;

    private readonly double _reach;
    private readonly int[] _ties;
    private readonly double[] _weights;
    private readonly double[] _node = new double[Nodes * Nodes * Nodes * 3];
    private readonly Scratch _scratch = new();

    private OrbRigField(OrbRig rig, double reach)
    {
        _reach = reach;
        _ties = new int[Nodes * Nodes * Nodes * Ties];
        _weights = new double[_ties.Length];
        ReadOnlySpan<float> rest = rig.PrimaryRest;
        Span<double> distance = stackalloc double[Ties];
        for (int node = 0; node < Nodes * Nodes * Nodes; node++)
        {
            OrbNearest.Find(rest, At(node / (Nodes * Nodes)), At((node / Nodes) % Nodes), At(node % Nodes), -1, _ties.AsSpan(node * Ties, Ties), distance);
            double sum = 0;
            for (int tie = 0; tie < Ties; tie++)
            {
                _weights[(node * Ties) + tie] = 1 / (Math.Sqrt(distance[tie]) + 1);
                sum += _weights[(node * Ties) + tie];
            }

            for (int tie = 0; tie < Ties; tie++)
            {
                _weights[(node * Ties) + tie] /= sum;
            }
        }
    }

    /// <summary>Gets the lattice's nodes' displacement, as last taken: x, y and z for each node, z fastest, then y, then x.</summary>
    internal ReadOnlySpan<double> Lattice => _node;

    /// <summary>Creates the field of a rig over a cube of its layer's space.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="reach">The cube's half-width, in the orb's units.</param>
    /// <returns>The field, still until its first <see cref="Take"/>.</returns>
    internal static OrbRigField Create(OrbRig rig, double reach)
    {
        ArgumentNullException.ThrowIfNull(rig);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reach);
        return new OrbRigField(rig, reach);
    }

    /// <summary>Takes the rig's displacement for a frame into the lattice's nodes.</summary>
    /// <param name="displacement">Every control point's displacement, primaries first: x, y and z for each.</param>
    internal void Take(ReadOnlySpan<double> displacement)
    {
        for (int node = 0; node < Nodes * Nodes * Nodes; node++)
        {
            double x = 0;
            double y = 0;
            double z = 0;
            for (int tie = node * Ties; tie < (node + 1) * Ties; tie++)
            {
                int at = _ties[tie] * 3;
                x += _weights[tie] * displacement[at];
                y += _weights[tie] * displacement[at + 1];
                z += _weights[tie] * displacement[at + 2];
            }

            _node[node * 3] = x;
            _node[(node * 3) + 1] = y;
            _node[(node * 3) + 2] = z;
        }
    }

    /// <summary>
    /// Moves places by the field, a share of its displacement: each smoothly between the lattice's eight nodes about it. The
    /// places are taken many at a time (<see cref="Vector{T}"/>): where each lies in the lattice and its eight corners' weights
    /// as vector math, without branches; then each place's eight corners read and blended in one sum (the CPU has no vector
    /// gather on every OS). In double precision, in the same order as one place at a time, so the result is the same.
    /// </summary>
    /// <param name="x">The places' x, moved in place.</param>
    /// <param name="y">The places' y.</param>
    /// <param name="z">The places' z.</param>
    /// <param name="share">The share of the field's displacement to move by.</param>
    internal void Move(Span<float> x, Span<float> y, Span<float> z, float share) => Move(x, y, z, share, _scratch);

    /// <summary>
    /// Moves places by the field as <see cref="Move(Span{float}, Span{float}, Span{float}, float)"/> does, working in a
    /// scratch of the caller's: so threads, each with its own scratch, can move their own places at once. Each place is
    /// moved on its own, so places moved in parts come out the same as moved all together.
    /// </summary>
    /// <param name="x">The places' x, moved in place.</param>
    /// <param name="y">The places' y.</param>
    /// <param name="z">The places' z.</param>
    /// <param name="share">The share of the field's displacement to move by.</param>
    /// <param name="scratch">The calling thread's own scratch.</param>
    internal void Move(Span<float> x, Span<float> y, Span<float> z, float share, Scratch scratch)
    {
        ArgumentNullException.ThrowIfNull(scratch);
        int many = Vector<float>.Count;
        int at = 0;
        for (; at <= x.Length - many; at += many)
        {
            MoveMany(x.Slice(at, many), y.Slice(at, many), z.Slice(at, many), share, scratch);
        }

        // The last few, fewer than a vector holds: moved in the spare places, as many at a time.
        int rest = x.Length - at;
        if (rest > 0)
        {
            Array.Clear(scratch.SpareX);
            Array.Clear(scratch.SpareY);
            Array.Clear(scratch.SpareZ);
            x[at..].CopyTo(scratch.SpareX);
            y[at..].CopyTo(scratch.SpareY);
            z[at..].CopyTo(scratch.SpareZ);
            MoveMany(scratch.SpareX, scratch.SpareY, scratch.SpareZ, share, scratch);
            scratch.SpareX.AsSpan(0, rest).CopyTo(x[at..]);
            scratch.SpareY.AsSpan(0, rest).CopyTo(y[at..]);
            scratch.SpareZ.AsSpan(0, rest).CopyTo(z[at..]);
        }
    }

    // One axis of a place's displacement: its eight corners' values (from its first corner's, one axis's) by their weights,
    // added from nothing in the corners' order.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Blend(ReadOnlySpan<double> node, ReadOnlySpan<double> w, int place, int many) =>
        0d + (w[place] * node[0]) + (w[many + place] * node[CornerZ]) + (w[(2 * many) + place] * node[CornerY])
        + (w[(3 * many) + place] * node[CornerY + CornerZ]) + (w[(4 * many) + place] * node[CornerX])
        + (w[(5 * many) + place] * node[CornerX + CornerZ]) + (w[(6 * many) + place] * node[CornerX + CornerY])
        + (w[(7 * many) + place] * node[CornerX + CornerY + CornerZ]);

    private void MoveMany(Span<float> x, Span<float> y, Span<float> z, float share, Scratch scratch)
    {
        Vector.Widen(new Vector<float>(x), out Vector<double> xLow, out Vector<double> xHigh);
        Vector.Widen(new Vector<float>(y), out Vector<double> yLow, out Vector<double> yHigh);
        Vector.Widen(new Vector<float>(z), out Vector<double> zLow, out Vector<double> zHigh);
        Corners(xLow, yLow, zLow, 0, scratch);
        Corners(xHigh, yHigh, zHigh, Vector<double>.Count, scratch);

        // Each place's eight corners (corner c is one node on in x if c has its 4 bit, in y its 2 bit, in z its 1 bit), blended from
        // nothing in the corners' order.
        ReadOnlySpan<double> node = _node;
        ReadOnlySpan<double> w = scratch.CornerWeights;
        double by = share;
        int many = x.Length;
        for (int place = 0; place < many; place++)
        {
            int b = (int)scratch.CornerBase[place];
            x[place] += (float)(Blend(node[b..], w, place, many) * by);
            y[place] += (float)(Blend(node[(b + 1)..], w, place, many) * by);
            z[place] += (float)(Blend(node[(b + 2)..], w, place, many) * by);
        }
    }

    // Where places lie in the lattice, many at a time, from the first given place on: each one's first corner (into
    // the scratch's corner bases, as an index of _node) and its eight corners' weights (into its corner weights, corner by corner).
    private void Corners(Vector<double> x, Vector<double> y, Vector<double> z, int first, Scratch scratch)
    {
        var reach = new Vector<double>(_reach);
        var scale = new Vector<double>((Nodes - 1) / (2 * _reach));
        var top = new Vector<double>(Nodes - 1.001);
        Vector<double> gx = Vector.Min(Vector.Max((x + reach) * scale, Vector<double>.Zero), top);
        Vector<double> gy = Vector.Min(Vector.Max((y + reach) * scale, Vector<double>.Zero), top);
        Vector<double> gz = Vector.Min(Vector.Max((z + reach) * scale, Vector<double>.Zero), top);
        Vector<double> ix = Vector.Floor(gx);
        Vector<double> iy = Vector.Floor(gy);
        Vector<double> iz = Vector.Floor(gz);
        Vector<double> fx = gx - ix;
        Vector<double> fy = gy - iy;
        Vector<double> fz = gz - iz;
        Vector<double> nx = Vector<double>.One - fx;
        Vector<double> ny = Vector<double>.One - fy;
        Vector<double> nz = Vector<double>.One - fz;
        Vector.ConvertToInt64((ix * CornerX) + (iy * CornerY) + (iz * CornerZ)).CopyTo(scratch.CornerBase.AsSpan(first));
        int many = scratch.CornerBase.Length;
        Span<double> w = scratch.CornerWeights;
        (nx * ny * nz).CopyTo(w[first..]);
        (nx * ny * fz).CopyTo(w[(many + first)..]);
        (nx * fy * nz).CopyTo(w[((2 * many) + first)..]);
        (nx * fy * fz).CopyTo(w[((3 * many) + first)..]);
        (fx * ny * nz).CopyTo(w[((4 * many) + first)..]);
        (fx * ny * fz).CopyTo(w[((5 * many) + first)..]);
        (fx * fy * nz).CopyTo(w[((6 * many) + first)..]);
        (fx * fy * fz).CopyTo(w[((7 * many) + first)..]);
    }

    private double At(int index) => -_reach + (2 * _reach * index / (Nodes - 1));

    /// <summary>
    /// What moving places works in, a vector's worth at a time: each place's first corner and its eight corners' weights,
    /// and the spare places the last few are moved in. Kept from frame to frame; one per thread that moves places.
    /// </summary>
    internal sealed class Scratch
    {
        /// <summary>Gets each place's first corner, as an index of the lattice's nodes.</summary>
        internal long[] CornerBase { get; } = new long[Vector<float>.Count];

        /// <summary>Gets each place's eight corners' weights, corner by corner.</summary>
        internal double[] CornerWeights { get; } = new double[8 * Vector<float>.Count];

        /// <summary>Gets the spare places' x.</summary>
        internal float[] SpareX { get; } = new float[Vector<float>.Count];

        /// <summary>Gets the spare places' y.</summary>
        internal float[] SpareY { get; } = new float[Vector<float>.Count];

        /// <summary>Gets the spare places' z.</summary>
        internal float[] SpareZ { get; } = new float[Vector<float>.Count];
    }
}
