// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The crust as a planet's shell (orb-planet.html, decided): the crust's 5,200 points, each moved along the surface at
/// random, more where the surface clumps, so the dots cluster and leave gaps (Tim: "you are trying to be too consistent
/// with the dots for the crsut and nto variing it up like it shoudl be."), each with its own size (mostly small, some
/// medium, a few large) and brightness, and each keeping its distance from the centre, so the edge is always a perfect
/// circle. It turns as one body (no rig drift) and carries surface features round with it: large light and dark regions
/// (Tim: "Okay so surface features (C)..."). A fixed light from the upper left gives a bright day side, a dark night side
/// and a clean edge line (Tim: "I agree with all"). Where the fog's particles are taken in, the crust brightens a little
/// (<see cref="Feed"/>). Seeded, so it is the same every time. Used by one thread at a time.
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

    private const uint VariedSeed = 101;
    private const double Ambient = 0.07;
    private const double LightFrom = -0.12;
    private const double LightTo = 0.22;
    private const double Peak = 1.7;
    private const double FeedSeconds = 0.5;
    private const double FeedGain = 0.35;
    private const double LandingSeconds = OrbFlow.LandingSeconds;
    private const int FedKeys = (int)(LandingSeconds / OrbGraph.KeySeconds) + 1;

    // The points' directions sorted into cubes of the feeding's reach, so a landing looks only at the points beside it.
    private const double Cell = 0.06;
    private static readonly int Cells = (int)Math.Ceiling(2 / Cell) + 1;
    private static readonly double FeedReach = Math.Cos(0.06);

    // The fixed light, from the upper left and toward the viewer.
    private static readonly double[] Light = Normalised(-0.72, 0.5, 0.48);

    // The surface features: three large, low waves over each point's direction, with a firm edge.
    private static readonly double[][] Lands = [[0.70, 0.10, -0.70, 1.3, 0.9], [-0.20, 0.95, 0.25, 1.7, 2.6], [0.55, -0.45, 0.70, 2.3, 4.2]];

    private readonly double[] _points = new double[OrbParticles.CrustCount * 3];
    private readonly double[] _directions = new double[OrbParticles.CrustCount * 3];
    private readonly double[] _size = new double[OrbParticles.CrustCount];
    private readonly double[] _light = new double[OrbParticles.CrustCount];
    private readonly double[] _land = new double[OrbParticles.CrustCount];
    private readonly int[] _cellStart = new int[(Cells * Cells * Cells) + 1];
    private readonly int[] _cellPoints = new int[OrbParticles.CrustCount];
    private readonly double[] _feed = new double[OrbParticles.CrustCount];
    private readonly Touched[] _touched = [.. Enumerable.Range(0, FedKeys).Select(_ => new Touched())];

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

        SortIntoCells();
    }

    /// <summary>Gets the crust's points on the planet's shell: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Points => _points;

    /// <summary>Gets each dot's own size: mostly small, some medium, a few large.</summary>
    internal ReadOnlySpan<double> Size => _size;

    /// <summary>Gets each dot's own brightness.</summary>
    internal ReadOnlySpan<double> Brightness => _light;

    /// <summary>Gets each point's surface feature: its share of light, dark seas to bright lands.</summary>
    internal ReadOnlySpan<double> Land => _land;

    /// <summary>Gets how much each point was last fed by the flow (<see cref="Feed"/>), 0..1.</summary>
    internal ReadOnlySpan<double> Fed => _feed;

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

    /// <summary>
    /// Brightens the crust where the fog's particles were taken in: each point near a landing, more the nearer, fading
    /// over half a second. The crust takes particles in only at keyframes; each keyframe's landings are turned from the
    /// fog's turn into the crust's own as the turns stood then, and the points they touch are found once, when the keyframe
    /// is first fed, and kept while its landings still brighten the crust.
    /// </summary>
    /// <param name="fog">The fog, at the frame's pose.</param>
    /// <param name="keyTick">The frame clock's tick at the fog's last keyframe.</param>
    /// <param name="turnBetween">How fast the fog turns ahead of the crust, in radians a second about the turn's axis.</param>
    internal void Feed(OrbFogPlay fog, long keyTick, double turnBetween)
    {
        ArgumentNullException.ThrowIfNull(fog);
        Array.Clear(_feed);
        for (int back = 0; back < FedKeys; back++)
        {
            double age = (back + fog.Into) * OrbGraph.KeySeconds;
            if (age >= LandingSeconds)
            {
                break;
            }

            long key = fog.Key - back;
            Touched touched = _touched[(int)(((key % FedKeys) + FedKeys) % FedKeys)];
            touched.Find(this, fog, key, keyTick - (back * OrbGraph.KeyFrames), turnBetween);
            touched.Add(_feed, FeedGain * Math.Exp(-age / FeedSeconds) / (1 - FeedReach));
        }

        for (int point = 0; point < _feed.Length; point++)
        {
            _feed[point] = Math.Min(1, _feed[point]);
        }
    }

    private static int CellOf(double coordinate) => Math.Clamp((int)((coordinate + 1) / Cell), 0, Cells - 1);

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

    /// <summary>Sorts the points into the cubes of their directions: each cube's points together, the cubes in order.</summary>
    private void SortIntoCells()
    {
        int[] cellOf = new int[OrbParticles.CrustCount];
        for (int point = 0; point < OrbParticles.CrustCount; point++)
        {
            int at = point * 3;
            cellOf[point] = (((CellOf(_directions[at]) * Cells) + CellOf(_directions[at + 1])) * Cells) + CellOf(_directions[at + 2]);
            _cellStart[cellOf[point] + 1]++;
        }

        for (int cell = 0; cell < Cells * Cells * Cells; cell++)
        {
            _cellStart[cell + 1] += _cellStart[cell];
        }

        int[] filled = new int[Cells * Cells * Cells];
        for (int point = 0; point < OrbParticles.CrustCount; point++)
        {
            _cellPoints[_cellStart[cellOf[point]] + filled[cellOf[point]]++] = point;
        }
    }

    /// <summary>Finds the points of one cube within the feeding's reach of a landing: each with how near it is.</summary>
    private void TouchCell(int cell, double x, double y, double z, List<int> points, List<double> nearness)
    {
        for (int at = _cellStart[cell]; at < _cellStart[cell + 1]; at++)
        {
            int point = _cellPoints[at];
            double facing = (x * _directions[point * 3]) + (y * _directions[(point * 3) + 1]) + (z * _directions[(point * 3) + 2]);
            if (facing > FeedReach)
            {
                points.Add(point);
                nearness.Add(facing - FeedReach);
            }
        }
    }

    /// <summary>Finds the points within the feeding's reach of a landing in the crust's own turn, from its cube and those beside it.</summary>
    private void Touch(double x, double y, double z, List<int> points, List<double> nearness)
    {
        int cx = CellOf(x);
        int cy = CellOf(y);
        int cz = CellOf(z);
        for (int ix = Math.Max(0, cx - 1); ix <= Math.Min(Cells - 1, cx + 1); ix++)
        {
            for (int iy = Math.Max(0, cy - 1); iy <= Math.Min(Cells - 1, cy + 1); iy++)
            {
                for (int iz = Math.Max(0, cz - 1); iz <= Math.Min(Cells - 1, cz + 1); iz++)
                {
                    TouchCell((((ix * Cells) + iy) * Cells) + iz, x, y, z, points, nearness);
                }
            }
        }
    }

    /// <summary>The crust's points one keyframe's landings touch, with how near each is, found once for the keyframe.</summary>
    private sealed class Touched
    {
        private readonly List<int> _points = [];
        private readonly List<double> _nearness = [];
        private long _key = long.MinValue;
        private long _tick = long.MinValue;
        private OrbStreams? _streams;

        /// <summary>Finds the points a keyframe's landings touch, unless they are the ones found last.</summary>
        internal void Find(OrbCrust crust, OrbFogPlay fog, long key, long tick, double turnBetween)
        {
            if (key == _key && tick == _tick && fog.Streams == _streams)
            {
                return;
            }

            _key = key;
            _tick = tick;
            _streams = fog.Streams;
            _points.Clear();
            _nearness.Clear();
            Span<double> landed = stackalloc double[3];
            (double sin, double cos) = Math.SinCos(turnBetween * tick / OrbOpening.FramesPerSecond);
            for (int stream = 0; stream < fog.Streams.Count; stream++)
            {
                if (fog.Lands(stream, key))
                {
                    fog.End(stream, landed);
                    crust.Touch((landed[0] * cos) + (landed[2] * sin), landed[1], (-landed[0] * sin) + (landed[2] * cos), _points, _nearness);
                }
            }
        }

        /// <summary>Adds the touched points' feeding, each its nearness times the keyframe's fade.</summary>
        internal void Add(double[] feed, double fade)
        {
            for (int at = 0; at < _points.Count; at++)
            {
                feed[_points[at]] += _nearness[at] * fade;
            }
        }
    }
}
