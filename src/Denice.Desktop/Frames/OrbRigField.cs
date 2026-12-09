// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// A rig's motion spread through the space of its layer, so anything of the layer can be carried by the rig's routes: the
/// fog's strings by the core rig's (each route a small offset on the layer's control points, so the fog's one set of lanes
/// is not the same twice as the walk draws new routes, and its 1.67 s ring no longer shows), the crust's geographic shapes
/// by the shell rig's. A coarse lattice over the layer's space ties each of its nodes once to its nearest primary control
/// points, nearer ones weighing more; each frame the nodes take the rig's displacement, and a place's displacement is the
/// lattice's, smoothly between its nodes (trilinear), so neighbouring places move together and a string never kinks.
/// Used by one thread at a time.
/// </summary>
internal sealed class OrbRigField
{
    private const int Nodes = 9;
    private const int Ties = 3;

    private readonly double _reach;
    private readonly int[] _ties;
    private readonly double[] _weights;
    private readonly double[] _node = new double[Nodes * Nodes * Nodes * 3];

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

    /// <summary>Moves places by the field, a share of its displacement: each smoothly between the lattice's nodes about it.</summary>
    /// <param name="x">The places' x, moved in place.</param>
    /// <param name="y">The places' y.</param>
    /// <param name="z">The places' z.</param>
    /// <param name="share">The share of the field's displacement to move by.</param>
    internal void Move(Span<float> x, Span<float> y, Span<float> z, float share)
    {
        double scale = (Nodes - 1) / (2 * _reach);
        for (int at = 0; at < x.Length; at++)
        {
            double gx = Math.Clamp((x[at] + _reach) * scale, 0, Nodes - 1.001);
            double gy = Math.Clamp((y[at] + _reach) * scale, 0, Nodes - 1.001);
            double gz = Math.Clamp((z[at] + _reach) * scale, 0, Nodes - 1.001);
            int ix = (int)gx;
            int iy = (int)gy;
            int iz = (int)gz;
            double fx = gx - ix;
            double fy = gy - iy;
            double fz = gz - iz;
            double dx = 0;
            double dy = 0;
            double dz = 0;
            for (int corner = 0; corner < 8; corner++)
            {
                int cx = corner >> 2;
                int cy = (corner >> 1) & 1;
                int cz = corner & 1;
                double w = (cx == 1 ? fx : 1 - fx) * (cy == 1 ? fy : 1 - fy) * (cz == 1 ? fz : 1 - fz);
                int node = ((((ix + cx) * Nodes) + iy + cy) * Nodes) + iz + cz;
                dx += w * _node[node * 3];
                dy += w * _node[(node * 3) + 1];
                dz += w * _node[(node * 3) + 2];
            }

            x[at] += (float)(dx * share);
            y[at] += (float)(dy * share);
            z[at] += (float)(dz * share);
        }
    }

    private double At(int index) => -_reach + (2 * _reach * index / (Nodes - 1));
}
