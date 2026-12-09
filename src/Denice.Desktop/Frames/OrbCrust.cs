// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The crust as a planet's shell (orb-planet.html, decided): the crust's 5,200 points, each moved along the surface at
/// random, more where the surface clumps, so the dots cluster and leave gaps (Tim: "you are trying to be too consistent
/// with the dots for the crsut and nto variing it up like it shoudl be."), each with its own size (mostly small, some
/// medium, a few large) and brightness, and each keeping its distance from the centre, so the edge is always a perfect
/// circle. It turns as one body (no rig drift) and carries surface features round with it: large light and dark regions
/// (Tim: "Okay so surface features (C)..."). A fixed light from the upper left gives a bright day side, a dark night side
/// and a clean edge line (Tim: "I agree with all"). Where the fog's particles are taken in, the crust brightens a little:
/// by <see cref="FeedGain"/> at a landing, less out to <see cref="FeedAngle"/> from it, fading over
/// <see cref="FeedSeconds"/>, which the GPU works out for each dot (<see cref="OrbLandings"/>). Seeded, so it is the same every time. Used by one thread at a time.
/// </summary>
internal sealed class OrbCrust
{
    /// <summary>The surface's own share of each dot's light.</summary>
    internal const double Surface = 0.45;

    /// <summary>The dots' size, as a share of the crust point's size.</summary>
    internal const double Dot = 1.5;

    /// <summary>The edge's glow: its light, its sharpness, and its share on the night side.</summary>
    internal const double Rim = 0.6;

    /// <summary>The edge glow's sharpness: the edge's nearness to this power.</summary>
    internal const double RimPower = 16;

    /// <summary>The edge glow's share on the night side.</summary>
    internal const double RimNight = 0.35;

    /// <summary>The links' share of their light.</summary>
    internal const double Links = 0.2;

    /// <summary>How much dimmer the far side is.</summary>
    internal const double DepthLight = 0.3;

    /// <summary>How much smaller the far side's dots are.</summary>
    internal const double DepthSize = 0.6;

    /// <summary>How long a landing brightens the crust, in seconds.</summary>
    internal const double FeedSeconds = 0.5;

    /// <summary>How much a landing brightens the crust.</summary>
    internal const double FeedGain = 0.35;

    /// <summary>How far from a landing the crust brightens, in radians.</summary>
    internal const double FeedAngle = 0.06;

    private const uint VariedSeed = 101;
    private const double Ambient = 0.07;
    private const double LightFrom = -0.12;
    private const double LightTo = 0.22;
    private const double Peak = 1.7;

    // The fixed light, from the upper left and toward the viewer.
    private static readonly double[] Light = Normalised(-0.72, 0.5, 0.48);

    // The surface features: three large, low waves over each point's direction, with a firm edge.
    private static readonly double[][] Lands = [[0.70, 0.10, -0.70, 1.3, 0.9], [-0.20, 0.95, 0.25, 1.7, 2.6], [0.55, -0.45, 0.70, 2.3, 4.2]];

    private readonly double[] _points = new double[OrbParticles.CrustCount * 3];
    private readonly double[] _directions = new double[OrbParticles.CrustCount * 3];
    private readonly double[] _size = new double[OrbParticles.CrustCount];
    private readonly double[] _light = new double[OrbParticles.CrustCount];
    private readonly double[] _land = new double[OrbParticles.CrustCount];

    private OrbCrust(ReadOnlySpan<double> crust)
    {
        var random = new SeededRandom(VariedSeed);
        for (int index = 0; index < OrbParticles.CrustCount; index++)
        {
            int at = index * 3;
            double x = crust[at];
            double y = crust[at + 1];
            double z = crust[at + 2];
            double r = Math.Sqrt((x * x) + (y * y) + (z * z));
            double clump = 0.5 + (0.5 * Math.Sin((3.1 * x / r) + 1.7) * Math.Sin((2.7 * y / r) + 0.4) * Math.Sin((3.6 * z / r) + 2.2));
            double reach = 0.5 + (1.4 * clump);
            double nx = x + ((random.Next() - 0.5) * 2 * reach);
            double ny = y + ((random.Next() - 0.5) * 2 * reach);
            double nz = z + ((random.Next() - 0.5) * 2 * reach);
            double n = Math.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
            _points[at] = nx * r / n;
            _points[at + 1] = ny * r / n;
            _points[at + 2] = nz * r / n;
            _directions[at] = nx / n;
            _directions[at + 1] = ny / n;
            _directions[at + 2] = nz / n;
            _size[index] = DotSize(random);
            _light[index] = 0.45 + (0.95 * random.Next());
            double field = 0;
            foreach (double[] wave in Lands)
            {
                field += Math.Sin((wave[3] * ((wave[0] * nx) + (wave[1] * ny) + (wave[2] * nz)) / n) + wave[4]);
            }

            // Dark seas (x0.08) and bright lands (x2.1).
            _land[index] = 0.08 + (2.0 * OrbLook.Smooth(((field / Lands.Length) + 0.05) / 0.3));
        }
    }

    /// <summary>Gets the cosine of <see cref="FeedAngle"/>: a landing brightens the points whose direction faces it more.</summary>
    internal static double FeedReach => Math.Cos(FeedAngle);

    /// <summary>
    /// Gets the SkSL function <c>lit(p)</c>, the fixed light on a point of the turned shell, as <see cref="Lit"/> gives it.
    /// </summary>
    internal static string LitFunction => $$"""
        float lit(float3 p) {
            float facing = dot(p, float3({{OrbShaders.Number(Light[0])}}, {{OrbShaders.Number(Light[1])}}, {{OrbShaders.Number(Light[2])}})) / max(length(p), 1e-6);
            return {{OrbShaders.Number(Ambient)}} + ({{OrbShaders.Number(Peak - Ambient)}} * smoothstep(0, 1, (facing - {{OrbShaders.Number(LightFrom)}}) / {{OrbShaders.Number(LightTo - LightFrom)}}));
        }
        """;

    /// <summary>Gets the crust's points on the planet's shell: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Points => _points;

    /// <summary>Gets each dot's own size: mostly small, some medium, a few large.</summary>
    internal ReadOnlySpan<double> Size => _size;

    /// <summary>Gets each dot's own brightness.</summary>
    internal ReadOnlySpan<double> Brightness => _light;

    /// <summary>Gets each point's surface feature: its share of light, dark seas to bright lands.</summary>
    internal ReadOnlySpan<double> Land => _land;

    /// <summary>Gets each point's direction from the centre: x, y and z for each.</summary>
    internal ReadOnlySpan<double> Directions => _directions;

    /// <summary>Makes the planet's crust from the crust's points.</summary>
    /// <param name="particles">The orb's particles.</param>
    /// <returns>The crust.</returns>
    internal static OrbCrust Create(OrbParticles particles)
    {
        ArgumentNullException.ThrowIfNull(particles);
        return new OrbCrust(particles.Crust);
    }

    /// <summary>
    /// The fixed light on a point of the turned shell: a bright day side and a dark night side, with a clear line between.
    /// </summary>
    /// <param name="x">The turned point's x.</param>
    /// <param name="y">The turned point's y, up.</param>
    /// <param name="z">The turned point's z, toward the viewer.</param>
    /// <returns>The light, 0.07 at night to 1.7 at full day.</returns>
    internal static double Lit(double x, double y, double z)
    {
        double n = Math.Sqrt((x * x) + (y * y) + (z * z));
        double facing = ((x * Light[0]) + (y * Light[1]) + (z * Light[2])) / (n > 0 ? n : 1);
        return Ambient + ((Peak - Ambient) * OrbLook.Smooth((facing - LightFrom) / (LightTo - LightFrom)));
    }

    /// <summary>A dot's own size: mostly small (7 in 10), some medium, a few large.</summary>
    private static double DotSize(SeededRandom random)
    {
        double pick = random.Next();
        if (pick < 0.7)
        {
            return 0.7 + (0.4 * random.Next());
        }

        return pick < 0.92 ? 1.4 + (0.6 * random.Next()) : 2.3 + (0.9 * random.Next());
    }

    private static double[] Normalised(double x, double y, double z)
    {
        double n = Math.Sqrt((x * x) + (y * y) + (z * z));
        return [x / n, y / n, z / n];
    }
}
