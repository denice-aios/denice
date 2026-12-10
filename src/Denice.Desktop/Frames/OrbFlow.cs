// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's fog as a flow (orb-planet.html, decided): 4,000 particles leave the core, travel out to the crust in about 2½
/// to 4½ seconds and are taken in there, then leave the core again. Tim: "THE CORE is the engine that is feeding the crust
/// and everythign else on the screen... THE particles are moving from the core OUT TO THE crust." Many fine currents (Tim:
/// "Great many fine curents looks good..."): 48 slowly drifting stream centres each particle turns toward, so the
/// particles gather into thin streams that curve, merge and part. Each path is jagged (Tim: "can you make the mmore jagged
/// and less predicatble on their paths?"): two sideways headings change only at random moments, a kink about every 0.5 s
/// and a zig about every 0.15 s, so a path runs straight and turns at sharp corners; at a kink a particle may break away
/// for good and take its own route all the way to the crust (Tim: "the pits that go out from the filiment shoudl find
/// thie way into the orb."). Each particle's thickness heads for a new random width at random moments (Tim: "The thickness
/// shifts... IN an unpredictable patterns.."), and each keeps its last <see cref="Trail"/> places, with their widths, for
/// its ribbon of light. The core is the feeding heart: births come from the very centre, irregularly, as the core pushes
/// (<see cref="Drive"/>).
/// <para>
/// It is the design's flow (orb-planet.js, flow with FLOWS.many and the heart's births) moved on in fixed ticks of the
/// frame clock (<see cref="TickSeconds"/>), and every number it draws comes from the seed, the particle and its life, so
/// the flow at a tick is the same however it got there: stepped frame by frame or rebuilt at once. It begins at the frame
/// clock's start already flowing: each particle joins somewhere along its first way out, or waiting to leave the core,
/// with no trail behind it yet, so nothing before the start is played. The same run records
/// the same video. The base design keeps each particle's sudden changes (its corners and its new widths) at least a third
/// of a second apart, at most 3 a second (Tim: "WE LIMITED all motion to 3 per seciond BY DESIGN"); the faster mode, while
/// the OS Reduce Motion setting is off, changes at the design's own moments. Positions are in the orb's units, before the
/// fog's turn. Every birth and every taking in falls on a knot of the fog's lanes (<see cref="OrbFogLanes.KnotFrames"/>).
/// </para>
/// <para>
/// The app no longer runs it each frame: it is the formula the fog's lanes are baked from ahead of time
/// (<see cref="OrbFogBake"/>), and the fog is played from them (<see cref="OrbFog"/>). Used by one thread at a time.
/// </para>
/// </summary>
internal sealed class OrbFlow
{
    /// <summary>The flow's particles.</summary>
    internal const int Count = OrbParticles.SphereCount;

    /// <summary>The places each particle keeps for its ribbon, newest first.</summary>
    internal const int Trail = 36;

    /// <summary>The flow's fixed tick: one frame of the frame clock.</summary>
    internal const double TickSeconds = 1.0 / OrbOpening.FramesPerSecond;

    /// <summary>The distance from the centre at which the crust takes a particle in.</summary>
    internal const double Taken = OrbParticles.CrustRadius - 0.8;

    /// <summary>The fewest seconds between two of a particle's sudden changes in the base design: at most 3 a second.</summary>
    internal const double ChangeGap = 1.0 / 3;

    /// <summary>How long a landing still brightens the crust, in seconds: shorter than any life, so one landing per particle.</summary>
    internal const double LandingSeconds = 2.5;

    /// <summary>The seconds over which the core's push is smoothed into its drive.</summary>
    internal const double DriveSeconds = 0.4;

    private const uint FlowSeed = 903;
    private const int Currents = 48;
    private const double Focus = 30;
    private const double Pull = 1.9;
    private const double Loose = 0.1;
    private const double KinkEvery = 0.5;
    private const double ZigEvery = 0.15;
    private const double BreakAway = 0.18;
    private const double StrayPull = 0.05;
    private const double OutSpeed = 8;
    private const double Wait = 0.4;
    private const double Swirl = 0.12;
    private const int Bins = 32;
    private const double BornFrom = 0.2;
    private const double BornTo = 1;
    private const int DriveTicks = 180;
    private const double JoinWaitTicks = Wait * OrbOpening.FramesPerSecond;
    private const long LandingTicks = (long)(LandingSeconds * OrbOpening.FramesPerSecond);
    private const long StepAtMost = 300;
    private const double Far = 0.5;
    private const uint ScheduleStream = 0;
    private const uint PathStream = 1;
    private const uint ParticleStream = 2;

    // Each current: its axis (k), its centre at rest (b), k x b, cos(lean), turn rate, phase and bend, as the design draws them.
    private readonly double[] _axis = new double[Currents * 3];
    private readonly double[] _rest = new double[Currents * 3];
    private readonly double[] _across = new double[Currents * 3];
    private readonly double[] _lean = new double[Currents];
    private readonly double[] _rate = new double[Currents];
    private readonly double[] _phase = new double[Currents];
    private readonly double[] _bend = new double[Currents];
    private readonly double[] _centres = new double[Bins * Currents * 3];

    // Each particle's own speed and pull, then its life: the life's ticks, its draws, and where and how it moves.
    private readonly double[] _speed = new double[Count];
    private readonly double[] _pull = new double[Count];
    private readonly uint[] _life = new uint[Count];
    private readonly long[] _bornAt = new long[Count];
    private readonly long[] _takenAt = new long[Count];
    private readonly long[] _nextBornAt = new long[Count];
    private readonly double[] _bornRadius = new double[Count];
    private readonly uint[] _draws = new uint[Count];
    private readonly bool[] _alive = new bool[Count];
    private readonly bool[] _stray = new bool[Count];
    private readonly double[] _dir = new double[Count * 3];
    private readonly double[] _radius = new double[Count];
    private readonly double[] _age = new double[Count];
    private readonly double[] _kink = new double[Count * 3];
    private readonly double[] _zig = new double[Count * 3];
    private readonly double[] _kinkAt = new double[Count];
    private readonly double[] _zigAt = new double[Count];
    private readonly double[] _thick = new double[Count];
    private readonly double[] _thickTo = new double[Count];
    private readonly double[] _thickRate = new double[Count];
    private readonly double[] _thickAt = new double[Count];
    private readonly double[] _quietUntil = new double[Count];
    private readonly long[] _changes = new long[Count];
    private readonly float[] _trail = new float[Count * Trail * 4];
    private readonly long[] _landedAt = new long[Count];
    private readonly double[] _landed = new double[Count * 3];
    private long _tick = long.MinValue;
    private bool _faster;

    private OrbFlow()
    {
        var random = new SeededRandom(FlowSeed);
        Span<double> k = stackalloc double[3];
        Span<double> o = stackalloc double[3];
        for (int current = 0; current < Currents; current++)
        {
            Unit(random, k);
            Unit(random, o);
            double ko = (k[0] * o[0]) + (k[1] * o[1]) + (k[2] * o[2]);
            double px = o[0] - (k[0] * ko);
            double py = o[1] - (k[1] * ko);
            double pz = o[2] - (k[2] * ko);
            double pn = Math.Sqrt((px * px) + (py * py) + (pz * pz));
            pn = pn > 0 ? pn : 1;
            double lean = (25 + (40 * random.Next())) * Math.PI / 180;
            (double sin, double cos) = Math.SinCos(lean);
            int at = current * 3;
            for (int axis = 0; axis < 3; axis++)
            {
                _axis[at + axis] = k[axis];
            }

            _rest[at] = (k[0] * cos) + (px / pn * sin);
            _rest[at + 1] = (k[1] * cos) + (py / pn * sin);
            _rest[at + 2] = (k[2] * cos) + (pz / pn * sin);
            _across[at] = (k[1] * _rest[at + 2]) - (k[2] * _rest[at + 1]);
            _across[at + 1] = (k[2] * _rest[at]) - (k[0] * _rest[at + 2]);
            _across[at + 2] = (k[0] * _rest[at + 1]) - (k[1] * _rest[at]);
            _lean[current] = cos;
            double period = 20 + (20 * random.Next());
            _rate[current] = 2 * Math.PI / period * (random.Next() < 0.5 ? -1 : 1);
            _phase[current] = random.Next() * 2 * Math.PI;
            _bend[current] = (random.Next() - 0.5) * 2.4;
        }

        for (int particle = 0; particle < Count; particle++)
        {
            uint draws = SeededRandom.Mix(FlowSeed, (uint)particle, ParticleStream);
            _speed[particle] = 0.75 + (0.55 * SeededRandom.Next(ref draws));
            _pull[particle] = Pull * (SeededRandom.Next(ref draws) < Loose ? 0.1 : 0.7 + (0.6 * SeededRandom.Next(ref draws)));
        }
    }

    /// <summary>Gets the tick the flow stands at, or <see cref="long.MinValue"/> before its first.</summary>
    internal long Tick => _tick;

    /// <summary>Gets each particle's kept places, newest at <see cref="Head"/>: x, y, z and the width there, per place.</summary>
    internal ReadOnlySpan<float> Places => _trail;

    /// <summary>Gets the slot of each particle's newest place among its <see cref="Trail"/>.</summary>
    internal int Head => (int)(((_tick % Trail) + Trail) % Trail);

    /// <summary>Creates the flow from its seed, before its first tick.</summary>
    /// <returns>The flow.</returns>
    internal static OrbFlow Create() => new();

    /// <summary>Gets the tick at or before a time of the frame clock.</summary>
    /// <param name="seconds">The frame clock's time.</param>
    /// <returns>The tick.</returns>
    internal static long TickAt(double seconds) => (long)Math.Floor((seconds * OrbOpening.FramesPerSecond) + 1e-6);

    /// <summary>
    /// Gets how hard the core pushes out its flow at a time: three unrelated slow waves, so it surges at uneven times
    /// (the feeding heart's irregular births).
    /// </summary>
    /// <param name="seconds">The time.</param>
    /// <returns>The push, at least 0.15; 1 on average.</returns>
    internal static double Push(double seconds)
    {
        double urge = (0.5 * Math.Sin((2 * Math.PI * seconds / 2.3) + 1)) + (0.35 * Math.Sin((2 * Math.PI * seconds / 3.7) + 2))
            + (0.3 * Math.Sin((2 * Math.PI * seconds / 5.9) + 0.5));
        return Math.Max(0.15, 1 + (0.75 * urge));
    }

    /// <summary>Gets whether a particle is on its way to the crust now.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>Whether it is alive.</returns>
    internal bool Alive(int particle) => _alive[particle];

    /// <summary>Gets a particle's distance from the centre.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The distance, in the orb's units.</returns>
    internal double Radius(int particle) => _radius[particle];

    /// <summary>Gets how long a particle has been on its way.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The seconds since it left the core.</returns>
    internal double Age(int particle) => _age[particle];

    /// <summary>Gets whether a particle has broken away from its stream.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>Whether it strays.</returns>
    internal bool Stray(int particle) => _stray[particle];

    /// <summary>Gets how many sudden changes (a corner or a new width) a particle has made since the flow was last rebuilt.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The count.</returns>
    internal long Changes(int particle) => _changes[particle];

    /// <summary>
    /// Gets where a particle was last taken in by the crust, if that was within <see cref="LandingSeconds"/> of the flow's
    /// tick: its direction from the centre, before the fog's turn, and the tick it landed.
    /// </summary>
    /// <param name="particle">The particle.</param>
    /// <param name="direction">The landing's direction, a unit vector: x, y and z.</param>
    /// <param name="tick">The landing's tick.</param>
    /// <returns>Whether it landed that recently.</returns>
    internal bool Landed(int particle, Span<double> direction, out long tick)
    {
        tick = _landedAt[particle];
        if (_tick == long.MinValue || tick <= _tick - LandingTicks || tick > _tick)
        {
            return false;
        }

        direction[0] = _landed[particle * 3];
        direction[1] = _landed[(particle * 3) + 1];
        direction[2] = _landed[(particle * 3) + 2];
        return true;
    }

    /// <summary>
    /// Gets how hard the core is pushing now: its push smoothed over <see cref="DriveSeconds"/>, from the ticks before.
    /// </summary>
    /// <returns>The drive, about 1.</returns>
    internal double Drive()
    {
        double drive = Push((_tick - DriveTicks) * TickSeconds);
        double ease = 1 - Math.Exp(-TickSeconds / DriveSeconds);
        for (long tick = _tick - DriveTicks + 1; tick <= _tick; tick++)
        {
            drive += (Push(tick * TickSeconds) - drive) * ease;
        }

        return drive;
    }

    /// <summary>
    /// Moves the flow to a time of the frame clock: tick by tick from where it stands, or, when the time is behind it or
    /// far ahead, rebuilt from each particle's life. Either way the flow at a tick is the same.
    /// </summary>
    /// <param name="seconds">The frame clock's time.</param>
    /// <param name="faster">Whether the faster mode plays: the OS Reduce Motion setting is off.</param>
    internal void MoveTo(double seconds, bool faster) => MoveToTick(TickAt(seconds), faster);

    /// <summary>Moves the flow to a tick, as <see cref="MoveTo"/>.</summary>
    /// <param name="tick">The tick.</param>
    /// <param name="faster">Whether the faster mode plays.</param>
    internal void MoveToTick(long tick, bool faster)
    {
        _faster = faster;
        tick = Math.Max(0, tick);
        if (tick == _tick)
        {
            return;
        }

        if (_tick == long.MinValue || tick < _tick || tick - _tick > StepAtMost)
        {
            Rebuild(tick);
            return;
        }

        while (_tick < tick)
        {
            Step(_tick + 1);
        }
    }

    /// <summary>
    /// Counts the particles born in each of a run of rings of ticks, from their schedules alone, moving nothing. The flow
    /// is rebuilt at its next move.
    /// </summary>
    /// <param name="from">The first ring's first tick.</param>
    /// <param name="ringTicks">The ticks of each ring.</param>
    /// <param name="rings">The rings.</param>
    /// <returns>Each ring's births.</returns>
    internal int[] BirthsPerRing(long from, int ringTicks, int rings)
    {
        var counts = new int[rings];
        long to = from + ((long)ringTicks * rings);
        for (int particle = 0; particle < Count; particle++)
        {
            uint life = 0;
            Schedule(particle, life, 0);
            while (_bornAt[particle] < to)
            {
                if (_bornAt[particle] >= from)
                {
                    counts[(_bornAt[particle] - from) / ringTicks]++;
                }

                life++;
                Schedule(particle, life, _nextBornAt[particle]);
            }
        }

        _tick = long.MinValue;
        return counts;
    }

    private static void Unit(SeededRandom random, Span<double> into)
    {
        double z = (2 * random.Next()) - 1;
        double a = random.Next() * 2 * Math.PI;
        double q = Math.Sqrt(1 - (z * z));
        into[0] = q * Math.Cos(a);
        into[1] = q * Math.Sin(a);
        into[2] = z;
    }

    private static double Exponential(ref uint draws) => -Math.Log(1 - SeededRandom.Next(ref draws));

    /// <summary>A particle's way out from the centre in one tick: fastest near the core, slowing toward the crust.</summary>
    private static double OutStep(double speed, double radius) => OutSpeed * speed * (1.6 - (1.2 * radius / OrbParticles.CrustRadius));

    /// <summary>The first tick at or after a tick that falls on the fog lanes' knots.</summary>
    private static long OnKnot(long tick) => (long)Math.Ceiling((double)tick / OrbFogLanes.KnotFrames) * OrbFogLanes.KnotFrames;

    /// <summary>Rebuilds the flow at a tick: each particle replays its life there (and the life before, if it landed recently).</summary>
    private void Rebuild(long tick)
    {
        long start = long.MaxValue;
        for (int particle = 0; particle < Count; particle++)
        {
            _landedAt[particle] = long.MinValue;
            _alive[particle] = false;
            uint life = 0;
            Schedule(particle, life, 0);
            long previousBorn = long.MinValue;
            long previousTaken = long.MinValue;
            while (_nextBornAt[particle] <= tick)
            {
                previousBorn = _bornAt[particle];
                previousTaken = _takenAt[particle];
                life++;
                Schedule(particle, life, _nextBornAt[particle]);
            }

            if (life > 0 && previousTaken > tick - LandingTicks && previousTaken > Math.Max(previousBorn, 0))
            {
                life--;
                Schedule(particle, life, previousBorn);
            }

            start = Math.Min(start, Math.Max(_bornAt[particle], 0));
        }

        for (long at = Math.Min(start, tick); at <= tick; at++)
        {
            Step(at);
        }

        _tick = tick;
    }

    /// <summary>
    /// Sets a particle's coming life: when it is born, when the crust takes it in, and when it is born again. Its first life
    /// was born before the flow begins, at its own moment up to one way out and a wait before, so it joins under way.
    /// </summary>
    private void Schedule(int particle, uint life, long bornAt)
    {
        uint draws = SeededRandom.Mix(FlowSeed + (uint)particle, life, ScheduleStream);
        double radius = BornFrom + ((BornTo - BornFrom) * SeededRandom.Next(ref draws));
        double rest = Exponential(ref draws);
        _life[particle] = life;
        _bornRadius[particle] = radius;
        long way = 0;
        double speed = _speed[particle];
        while (radius < Taken)
        {
            radius += OutStep(speed, radius) * TickSeconds;
            way++;
        }

        // On the fog lanes' knots (OrbFogLanes): every birth and every taking in falls on one.
        way = OnKnot(way);
        if (life == 0)
        {
            bornAt = OnKnot(bornAt - (long)(SeededRandom.Next(ref draws) * (way + JoinWaitTicks)));
        }

        long takenAt = bornAt + way;
        _bornAt[particle] = bornAt;
        _takenAt[particle] = takenAt;
        long next = takenAt;
        double waited = 0;
        while (waited < rest)
        {
            next++;
            waited += Push(next * TickSeconds) / Wait * TickSeconds;
        }

        _nextBornAt[particle] = OnKnot(next);
    }

    /// <summary>One tick of the flow: the currents drift, particles are born, move, and are taken in by the crust.</summary>
    private void Step(long tick)
    {
        double t = tick * TickSeconds;
        _tick = tick;
        PlaceCurrents(t);

        // The swirl's axis, turning slowly.
        double swirlX = Math.Sin(0.05 * t);
        const double swirlY = 0.8;
        double swirlZ = Math.Cos(0.05 * t);
        int head = (int)(((tick % Trail) + Trail) % Trail);
        for (int particle = 0; particle < Count; particle++)
        {
            if (!_alive[particle])
            {
                Appear(particle, tick);
                continue;
            }

            Move(particle, swirlX, swirlY, swirlZ);
            if (tick >= _takenAt[particle])
            {
                Land(particle, tick);
                continue;
            }

            Keep(particle, head);
        }
    }

    /// <summary>
    /// Each current's centre at a time, at each of its distances from the core: it circles slowly about its own axis and is
    /// turned further with distance, so its stream curves from the core to the crust.
    /// </summary>
    private void PlaceCurrents(double t)
    {
        for (int bin = 0; bin < Bins; bin++)
        {
            double outward = (bin + 0.5) / Bins;
            for (int current = 0; current < Currents; current++)
            {
                (double sin, double cos) = Math.SinCos((_rate[current] * t) + _phase[current] + (_bend[current] * outward));
                int at = current * 3;
                int to = ((bin * Currents) + current) * 3;
                for (int axis = 0; axis < 3; axis++)
                {
                    _centres[to + axis] = (_rest[at + axis] * cos) + (_across[at + axis] * sin) + (_axis[at + axis] * _lean[current] * (1 - cos));
                }
            }
        }
    }

    /// <summary>
    /// A waiting particle is born when its moment comes, or, at the flow's start, joins its life under way; a life already
    /// over at the start never shows, and the next one waits.
    /// </summary>
    private void Appear(int particle, long tick)
    {
        while (tick == Math.Max(_bornAt[particle], 0) && _takenAt[particle] <= tick)
        {
            Schedule(particle, _life[particle] + 1, _nextBornAt[particle]);
        }

        if (tick == Math.Max(_bornAt[particle], 0))
        {
            Born(particle, tick);
        }
    }

    private void Born(int particle, long tick)
    {
        _draws[particle] = SeededRandom.Mix(FlowSeed + (uint)particle, _life[particle], PathStream);
        ref uint draws = ref _draws[particle];
        int at = particle * 3;
        double z = (2 * SeededRandom.Next(ref draws)) - 1;
        double a = SeededRandom.Next(ref draws) * 2 * Math.PI;
        double q = Math.Sqrt(1 - (z * z));
        _dir[at] = q * Math.Cos(a);
        _dir[at + 1] = q * Math.Sin(a);
        _dir[at + 2] = z;

        // Joined under way at the flow's start: as far out as its way had taken it.
        double radius = _bornRadius[particle];
        double speed = _speed[particle];
        for (long skipped = tick - _bornAt[particle]; skipped > 0; skipped--)
        {
            radius += OutStep(speed, radius) * TickSeconds;
        }

        _radius[particle] = radius;
        _age[particle] = (tick - _bornAt[particle]) * TickSeconds;
        _alive[particle] = true;
        _stray[particle] = false;

        // Its first third of a second is quiet, so a new life never changes sooner after the last life's last change.
        _quietUntil[particle] = _age[particle] + ChangeGap;
        _thick[particle] = 0.4 + (0.8 * SeededRandom.Next(ref draws));
        NewThickness(particle);
        Array.Clear(_kink, at, 3);
        Array.Clear(_zig, at, 3);
        _kinkAt[particle] = _age[particle] + (Exponential(ref draws) * KinkEvery);
        _zigAt[particle] = _age[particle] + (Exponential(ref draws) * ZigEvery);

        // No trail yet: every kept place is where it was born.
        for (int slot = 0; slot < Trail; slot++)
        {
            Keep(particle, slot);
        }
    }

    /// <summary>A new width to head for: mostly between, sometimes a pinch or a swell, reached slowly or suddenly.</summary>
    private void NewThickness(int particle)
    {
        ref uint draws = ref _draws[particle];
        double pick = SeededRandom.Next(ref draws);
        if (pick < 0.15)
        {
            _thickTo[particle] = 0.15 + (0.2 * SeededRandom.Next(ref draws));
        }
        else
        {
            _thickTo[particle] = pick > 0.85 ? 1.8 + (1.2 * SeededRandom.Next(ref draws)) : 0.5 + (0.9 * SeededRandom.Next(ref draws));
        }

        _thickRate[particle] = SeededRandom.Next(ref draws) < 0.3 ? 1 / (0.05 + (0.08 * SeededRandom.Next(ref draws))) : 1 / (0.3 + (0.6 * SeededRandom.Next(ref draws)));
        _thickAt[particle] = _age[particle] + 0.05 + (Exponential(ref draws) * 0.35);
    }

    /// <summary>Whether a sudden change falls due now: at its moment, and in the base design no sooner than a third of a second after the last.</summary>
    private bool Due(int particle, double at)
    {
        double age = _age[particle];
        return age >= at && (_faster || age >= _quietUntil[particle]);
    }

    private void Changed(int particle)
    {
        _changes[particle]++;
        _quietUntil[particle] = _age[particle] + ChangeGap;
    }

    private void Move(int particle, double swirlX, double swirlY, double swirlZ)
    {
        int at = particle * 3;
        double x = _dir[at];
        double y = _dir[at + 1];
        double z = _dir[at + 2];
        double radius = _radius[particle];
        Span<double> toward = stackalloc double[3];
        double total = Toward(x, y, z, radius, toward);
        Corners(particle);
        double g = _pull[particle] / total * (_stray[particle] ? StrayPull : 1);
        double inv = 1 / radius;

        // The headings stay along the surface (their outward part dropped), as angles per second at this distance.
        double hx = _kink[at] + _zig[at];
        double hy = _kink[at + 1] + _zig[at + 1];
        double hz = _kink[at + 2] + _zig[at + 2];
        double hd = (hx * x) + (hy * y) + (hz * z);
        hx = (hx - (hd * x)) * inv;
        hy = (hy - (hd * y)) * inv;
        hz = (hz - (hd * z)) * inv;
        double nx = x + (((g * toward[0]) + hx + (Swirl * ((swirlY * z) - (swirlZ * y)))) * TickSeconds);
        double ny = y + (((g * toward[1]) + hy + (Swirl * ((swirlZ * x) - (swirlX * z)))) * TickSeconds);
        double nz = z + (((g * toward[2]) + hz + (Swirl * ((swirlX * y) - (swirlY * x)))) * TickSeconds);
        double n = Math.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
        _dir[at] = nx / n;
        _dir[at + 1] = ny / n;
        _dir[at + 2] = nz / n;
        _radius[particle] = radius + (OutStep(_speed[particle], radius) * TickSeconds);
        _age[particle] += TickSeconds;
    }

    /// <summary>
    /// The way the currents near a direction pull it, along the surface, each weighted by its nearness: the pull's sum into
    /// <paramref name="toward"/>, and the weights' total.
    /// </summary>
    private double Toward(double x, double y, double z, double radius, Span<double> toward)
    {
        int bin = Math.Min(Bins - 1, (int)Math.Floor(radius / OrbParticles.CrustRadius * Bins));
        double total = 1e-30;
        toward.Clear();
        for (int current = 0, c = bin * Currents * 3; current < Currents; current++, c += 3)
        {
            double cx = _centres[c];
            double cy = _centres[c + 1];
            double cz = _centres[c + 2];
            double facing = (cx * x) + (cy * y) + (cz * z);
            if (facing < Far)
            {
                // A current this far off pulls less than e^-15 of a near one: none.
                continue;
            }

            double w = Math.Exp(Focus * (facing - 1));
            total += w;
            toward[0] += w * (cx - (facing * x));
            toward[1] += w * (cy - (facing * y));
            toward[2] += w * (cz - (facing * z));
        }

        return total;
    }

    /// <summary>The corners and widths: a new kink or zig heading, or a new width, at the particle's own random moments.</summary>
    private void Corners(int particle)
    {
        ref uint draws = ref _draws[particle];
        if (Due(particle, _kinkAt[particle]))
        {
            Heading(particle, _kink, 15, 50, against: false);
            _kinkAt[particle] = _age[particle] + 0.15 + (Exponential(ref draws) * KinkEvery);
            _stray[particle] |= SeededRandom.Next(ref draws) < BreakAway;
            Changed(particle);
        }

        if (Due(particle, _thickAt[particle]))
        {
            NewThickness(particle);
            Changed(particle);
        }

        _thick[particle] += (_thickTo[particle] - _thick[particle]) * (1 - Math.Exp(-_thickRate[particle] * TickSeconds));
        if (Due(particle, _zigAt[particle]))
        {
            bool against = SeededRandom.Next(ref draws) < 0.8;
            Heading(particle, _zig, 5, 15, against);
            _zigAt[particle] = _age[particle] + 0.05 + (Exponential(ref draws) * ZigEvery);
            Changed(particle);
        }
    }

    /// <summary>
    /// A new sideways heading, in units per second along the surface, at an angle between the bounds off outward; against:
    /// leaning away from the old one, so the path zig-zags.
    /// </summary>
    private void Heading(int particle, double[] into, double low, double high, bool against)
    {
        ref uint draws = ref _draws[particle];
        int at = particle * 3;
        double x = _dir[at];
        double y = _dir[at + 1];
        double z = _dir[at + 2];
        double uz = (2 * SeededRandom.Next(ref draws)) - 1;
        double ua = SeededRandom.Next(ref draws) * 2 * Math.PI;
        double uq = Math.Sqrt(1 - (uz * uz));
        double ux = uq * Math.Cos(ua);
        double uy = uq * Math.Sin(ua);
        double d = (ux * x) + (uy * y) + (uz * z);
        double hx = ux - (d * x);
        double hy = uy - (d * y);
        double hz = uz - (d * z);
        double old = (into[at] * hx) + (into[at + 1] * hy) + (into[at + 2] * hz);
        if (against && old > 0)
        {
            double size = (into[at] * into[at]) + (into[at + 1] * into[at + 1]) + (into[at + 2] * into[at + 2]);
            size = size > 0 ? size : 1;
            hx -= 2 * old * into[at] / size;
            hy -= 2 * old * into[at + 1] / size;
            hz -= 2 * old * into[at + 2] / size;
        }

        double n = Math.Sqrt((hx * hx) + (hy * hy) + (hz * hz));
        n = n > 0 ? n : 1;
        double v = Math.Tan((low + ((high - low) * SeededRandom.Next(ref draws))) * Math.PI / 180) * OutStep(_speed[particle], _radius[particle]);
        into[at] = hx / n * v;
        into[at + 1] = hy / n * v;
        into[at + 2] = hz / n * v;
    }

    /// <summary>The crust takes a particle in: it lands, and its next life is set.</summary>
    private void Land(int particle, long tick)
    {
        _alive[particle] = false;
        _landedAt[particle] = tick;
        Array.Copy(_dir, particle * 3, _landed, particle * 3, 3);
        Schedule(particle, _life[particle] + 1, _nextBornAt[particle]);
    }

    private void Keep(int particle, int slot)
    {
        int at = particle * 3;
        int to = ((particle * Trail) + slot) * 4;
        double radius = _radius[particle];
        _trail[to] = (float)(_dir[at] * radius);
        _trail[to + 1] = (float)(_dir[at + 1] * radius);
        _trail[to + 2] = (float)(_dir[at + 2] * radius);
        _trail[to + 3] = (float)_thick[particle];
    }
}
