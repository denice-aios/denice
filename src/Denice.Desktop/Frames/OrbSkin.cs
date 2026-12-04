// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// How the rig's control points move the sphere's particles: each particle is tied to its <see cref="Ties"/> nearest control
/// points at rest, each tie weighted by inverse square distance, the weights summing to one. A particle moves by its ties'
/// weighted displacements. The bake fits the control points' displacements through the same ties, so what it stores moves
/// the particles as the approved orb moved them, region by region.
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

    /// <summary>Ties each particle to its nearest control points.</summary>
    /// <param name="rest">The particles at rest: x, y and z for each.</param>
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
            nearest.Fill(double.MaxValue);
            for (int point = 0; point < controls; point++)
            {
                double dx = rest[particle * 3] - controlRest[point * 3];
                double dy = rest[(particle * 3) + 1] - controlRest[(point * 3) + 1];
                double dz = rest[(particle * 3) + 2] - controlRest[(point * 3) + 2];
                double distance = (dx * dx) + (dy * dy) + (dz * dz);
                for (int tie = 0; tie < Ties; tie++)
                {
                    if (distance < nearest[tie])
                    {
                        for (int later = Ties - 1; later > tie; later--)
                        {
                            nearest[later] = nearest[later - 1];
                            control[at + later] = control[at + later - 1];
                        }

                        nearest[tie] = distance;
                        control[at + tie] = point;
                        break;
                    }
                }
            }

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

    /// <summary>Moves the particles from rest by their ties' displacements.</summary>
    /// <param name="rest">The particles at rest.</param>
    /// <param name="displacement">The control points' displacements: x, y and z for each.</param>
    /// <param name="position">The particles' positions.</param>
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

    /// <summary>Fits the control points' displacements to the particles' displacements: each the tie-weighted mean.</summary>
    /// <param name="moved">The particles' displacements from rest: x, y and z for each.</param>
    /// <param name="displacement">The control points' displacements.</param>
    internal void Fit(ReadOnlySpan<double> moved, Span<double> displacement)
    {
        int controls = displacement.Length / 3;
        Span<double> total = controls <= 256 ? stackalloc double[controls] : new double[controls];
        total.Clear();
        displacement.Clear();
        for (int at = 0; at < _control.Length; at++)
        {
            int particle = at / Ties;
            int point = _control[at];
            double w = _weight[at];
            total[point] += w;
            for (int axis = 0; axis < 3; axis++)
            {
                displacement[(point * 3) + axis] += w * moved[(particle * 3) + axis];
            }
        }

        for (int point = 0; point < controls; point++)
        {
            for (int axis = 0; total[point] > 0 && axis < 3; axis++)
            {
                displacement[(point * 3) + axis] /= total[point];
            }
        }
    }
}
