// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// How a rig's control points (<see cref="OrbRig"/>), primaries and secondaries, move a group of the orb's points: each
/// point is tied to its <see cref="Ties"/> nearest control points at rest, each tie weighted by inverse square distance,
/// the weights summing to one. A point moves by its ties' weighted displacements.
/// </summary>
internal sealed class OrbSkin
{
    /// <summary>The control points each particle is tied to.</summary>
    internal const int Ties = 4;

    private const double Softening = 1;
    private readonly int[] _control;
    private readonly double[] _weight;

    private OrbSkin(int[] control, double[] weight)
    {
        _control = control;
        _weight = weight;
    }

    /// <summary>Ties each point to its nearest control points.</summary>
    /// <param name="rest">The points at rest: x, y and z for each.</param>
    /// <param name="controlRest">The control points at rest: x, y and z for each.</param>
    /// <returns>The ties.</returns>
    internal static OrbSkin Bind(ReadOnlySpan<double> rest, ReadOnlySpan<float> controlRest)
    {
        int particles = rest.Length / 3;
        int controls = controlRest.Length / 3;
        if (controls < Ties)
        {
            throw new InvalidDataException("The orb's rig has fewer control points than each particle's ties.");
        }

        var control = new int[particles * Ties];
        var weight = new double[particles * Ties];
        Span<double> nearest = stackalloc double[Ties];
        for (int particle = 0; particle < particles; particle++)
        {
            int at = particle * Ties;
            OrbNearest.Find(controlRest, rest[particle * 3], rest[(particle * 3) + 1], rest[(particle * 3) + 2], -1, control.AsSpan(at, Ties), nearest);
            double total = 0;
            for (int tie = 0; tie < Ties; tie++)
            {
                weight[at + tie] = 1 / (nearest[tie] + Softening);
                total += weight[at + tie];
            }

            for (int tie = 0; tie < Ties; tie++)
            {
                weight[at + tie] /= total;
            }
        }

        return new OrbSkin(control, weight);
    }

    /// <summary>Moves the points from rest by their ties' displacements.</summary>
    /// <param name="rest">The points at rest.</param>
    /// <param name="displacement">The control points' displacements: x, y and z for each.</param>
    /// <param name="position">The points' positions.</param>
    internal void Pose(ReadOnlySpan<double> rest, ReadOnlySpan<double> displacement, Span<double> position)
    {
        int particles = rest.Length / 3;
        for (int particle = 0; particle < particles; particle++)
        {
            double x = rest[particle * 3];
            double y = rest[(particle * 3) + 1];
            double z = rest[(particle * 3) + 2];
            for (int tie = 0; tie < Ties; tie++)
            {
                int point = _control[(particle * Ties) + tie] * 3;
                double w = _weight[(particle * Ties) + tie];
                x += w * displacement[point];
                y += w * displacement[point + 1];
                z += w * displacement[point + 2];
            }

            position[particle * 3] = x;
            position[(particle * 3) + 1] = y;
            position[(particle * 3) + 2] = z;
        }
    }
}
