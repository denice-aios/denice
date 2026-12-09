// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The approved orb's seeded particles (denice-orb.js, seed 11), drawn once in its order: the sphere's starting ball and
/// each particle's life phase, the crust's thin shell and its links, the core's points at rest (the nexus, the living core,
/// where the approved orb's core points start) and each core point's stagger in the morph. Every group is doubled from the
/// approved orb's (Tim: "I THOUGHT I DOUBLED IT."): core 12,000, sphere 4,000, crust 5,200. The sphere and the crust follow
/// the shell rig and the core follows the core rig (<see cref="OrbBody"/>).
/// </summary>
internal sealed class OrbParticles
{
    /// <summary>The sphere's particles.</summary>
    internal const int SphereCount = 4000;

    /// <summary>The crust's points.</summary>
    internal const int CrustCount = 5200;

    /// <summary>The core's points.</summary>
    internal const int CoreCount = 12000;

    /// <summary>The crust's radius, where JARVIS's cloud visibly ends.</summary>
    internal const double CrustRadius = 25.5;

    /// <summary>The core's radius at rest, in the orb's units: the approved orb's, 0.45 of idle's radius.</summary>
    internal const double CoreRadius = OrbScene.IdleRadius * 0.45;

    private const uint OrbSeed = 11;
    private readonly double[] _rest = new double[SphereCount * 3];
    private readonly double[] _phase = new double[SphereCount];
    private readonly double[] _crust = new double[CrustCount * 3];
    private readonly double[] _coreOrder = new double[CoreCount];
    private readonly double[] _coreRest = new double[CoreCount * 3];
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

            // denice-orb.js's nexus at its start: a golden-angle ball, each point at its own share of the core's radius.
            (double sin, double cos) = Math.SinCos(index * 2.39996);
            double zz = (2 * ((index + 0.5) / CoreCount)) - 1;
            double ring = Math.Sqrt(1 - (zz * zz));
            double r = (0.65 + (1.9 * (0.5 + (0.5 * Math.Sin(index * 1.7))))) / 2.55 * CoreRadius;
            _coreRest[index * 3] = r * ring * cos;
            _coreRest[(index * 3) + 1] = r * ring * sin;
            _coreRest[(index * 3) + 2] = r * zz;
        }

        _crustLinks = LinkCrust(_crust);
    }

    /// <summary>Gets the sphere's starting ball: x, y and z for each particle, in the orb's units.</summary>
    internal ReadOnlySpan<double> Rest => _rest;

    /// <summary>Gets each sphere particle's life phase.</summary>
    internal ReadOnlySpan<double> Phase => _phase;

    /// <summary>Gets the crust's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Crust => _crust;

    /// <summary>Gets the crust's links: pairs of crust point indexes, each line drawn from the first to the second.</summary>
    internal ReadOnlySpan<int> CrustLinks => _crustLinks;

    /// <summary>Gets the core's points at rest: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> CoreRest => _coreRest;

    /// <summary>Gets each core point's stagger in the morph, 0..0.35.</summary>
    internal ReadOnlySpan<double> CoreOrder => _coreOrder;

    /// <summary>Draws the approved orb's particles from its seed.</summary>
    /// <returns>The particles.</returns>
    internal static OrbParticles Create() => new();

    /// <summary>Joins every second crust point to each of its two nearest neighbours, once: pairs of (point, neighbour).</summary>
    private static int[] LinkCrust(double[] crust)
    {
        var links = new int[CrustCount * 2];
        Span<int> found = stackalloc int[2];
        Span<double> distance = stackalloc double[2];
        for (int index = 0; index < CrustCount; index += 2)
        {
            OrbNearest.Find<double>(crust, crust[index * 3], crust[(index * 3) + 1], crust[(index * 3) + 2], index, found, distance);
            int nearest = found[0];
            int second = found[1];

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
