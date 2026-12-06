// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The approved orb's seeded particles (denice-orb.js, seed 11), drawn once in its order: the sphere's starting ball and
/// each particle's drift phase, the crust's thin shell and its links, and each core point's stagger in the morph. The bake
/// (<see cref="OrbMotionBake"/>) and the orb (<see cref="OrbScene"/>) read the same particles, so the stored motion moves
/// the orb that is drawn.
/// </summary>
internal sealed class OrbParticles
{
    /// <summary>The sphere's particles.</summary>
    internal const int SphereCount = 2000;

    /// <summary>The crust's points.</summary>
    internal const int CrustCount = 2600;

    /// <summary>The core's points.</summary>
    internal const int CoreCount = 6000;

    /// <summary>The crust's radius, where JARVIS's cloud visibly ends.</summary>
    internal const double CrustRadius = 25.5;

    private const uint OrbSeed = 11;
    private readonly double[] _rest = new double[SphereCount * 3];
    private readonly double[] _phase = new double[SphereCount];
    private readonly double[] _crust = new double[CrustCount * 3];
    private readonly double[] _coreOrder = new double[CoreCount];
    private readonly int[] _crustLinks;

    private OrbParticles()
    {
        var random = new SeededRandom(OrbSeed);
        for (int index = 0; index < SphereCount; index++)
        {
            double theta = random.Next() * Math.PI * 2;
            double phi = Math.Acos((2 * random.Next()) - 1);
            double radius = Math.Pow(random.Next(), 0.5) * 25;
            _rest[index * 3] = radius * Math.Sin(phi) * Math.Cos(theta);
            _rest[(index * 3) + 1] = radius * Math.Sin(phi) * Math.Sin(theta);
            _rest[(index * 3) + 2] = radius * Math.Cos(phi);
            _phase[index] = random.Next() * 1000;
        }

        for (int index = 0; index < CrustCount; index++)
        {
            double y = 1 - ((index + 0.5) / CrustCount * 2);
            double ring = Math.Sqrt(1 - (y * y));
            double theta = index * 2.399963;
            double radius = CrustRadius * (0.97 + (random.Next() * 0.03));
            _crust[index * 3] = Math.Cos(theta) * ring * radius;
            _crust[(index * 3) + 1] = y * radius;
            _crust[(index * 3) + 2] = Math.Sin(theta) * ring * radius;
        }

        for (int index = 0; index < CoreCount; index++)
        {
            _coreOrder[index] = random.Next() * 0.35;
        }

        _crustLinks = LinkCrust(_crust);
    }

    /// <summary>Gets the sphere's starting ball: x, y and z for each particle, in the orb's units.</summary>
    internal ReadOnlySpan<double> Rest => _rest;

    /// <summary>Gets each sphere particle's drift phase.</summary>
    internal ReadOnlySpan<double> Phase => _phase;

    /// <summary>Gets the crust's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Crust => _crust;

    /// <summary>Gets the crust's links: pairs of crust point indexes, each line drawn from the first to the second.</summary>
    internal ReadOnlySpan<int> CrustLinks => _crustLinks;

    /// <summary>Gets each core point's stagger in the morph, 0..0.35.</summary>
    internal ReadOnlySpan<double> CoreOrder => _coreOrder;

    /// <summary>Draws the approved orb's particles from its seed.</summary>
    /// <returns>The particles.</returns>
    internal static OrbParticles Create() => new();

    /// <summary>Joins every second crust point to each of its two nearest neighbours, once: pairs of (point, neighbour).</summary>
    private static int[] LinkCrust(double[] crust)
    {
        var links = new int[CrustCount * 2];
        for (int index = 0; index < CrustCount; index += 2)
        {
            int nearest = -1;
            int second = -1;
            double nearestDistance = double.MaxValue;
            double secondDistance = double.MaxValue;
            for (int other = 0; other < CrustCount; other++)
            {
                if (other == index)
                {
                    continue;
                }

                double dx = crust[index * 3] - crust[other * 3];
                double dy = crust[(index * 3) + 1] - crust[(other * 3) + 1];
                double dz = crust[(index * 3) + 2] - crust[(other * 3) + 2];
                double distance = (dx * dx) + (dy * dy) + (dz * dz);
                if (distance < nearestDistance)
                {
                    (second, secondDistance) = (nearest, nearestDistance);
                    (nearest, nearestDistance) = (other, distance);
                }
                else if (distance < secondDistance)
                {
                    (second, secondDistance) = (other, distance);
                }
            }

            // denice-orb.js: links.push(i, a, i, b), two pairs that each start at this point; the index steps by two, so its
            // four slots never meet the next point's.
            links[index * 2] = index;
            links[(index * 2) + 1] = nearest;
            links[(index * 2) + 2] = index;
            links[(index * 2) + 3] = second;
        }

        return links;
    }
}
