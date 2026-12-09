// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog played for one frame from its stored motion (<see cref="OrbFog"/>): nothing is simulated. The frame's pose names
/// the keyframes the walk has passed and the time into the step; at each keyframe every particle has moved one slot out
/// along its stream (<see cref="OrbStreams"/>), and between keyframes it moves on along the stored path to the next slot,
/// so its place, and its ribbon, which is the stream's path behind it, are read from the store. The fog rig, evaluated on
/// the pose's step and route, moves each stream through a few knots along it, tied to the rig as the core's points are
/// (<see cref="OrbSkin"/>), and more toward the crust: the streams leave the very centre unmoved. The crust takes a
/// particle in at the keyframe it reaches the stream's end (<see cref="Lands"/>), and the feeding heart pushes as hard as
/// particles leave the core (<see cref="Drive"/>). Positions are in the orb's units, before the fog's turn. Used by one
/// thread at a time.
/// </summary>
internal sealed class OrbFogPlay
{
    /// <summary>The places along each particle's ribbon: its head, then the stream's points behind it.</summary>
    internal const int RibbonPlaces = 13;

    /// <summary>The numbers for each place of a ribbon: x, y, z, the width there and the frames of its way it is behind the head.</summary>
    internal const int RibbonValues = 5;

    /// <summary>The frames a stream's way takes between two of its points.</summary>
    internal const double FramesPerPoint = (double)OrbGraph.KeyFrames / OrbStreams.PointsPerSlot;

    /// <summary>The distance from the centre at which the crust takes a particle in: the flow's.</summary>
    internal const double Taken = OrbFlow.Taken;

    private const int Knots = 4;
    private const int Labels = OrbMotionBake.IdleKeys;
    private const double DriveSeconds = 0.4;

    private readonly OrbRig _rig;
    private readonly Mode _steady;
    private readonly Mode _faster;
    private readonly double[] _controls;
    private readonly int _capacity;
    private readonly int[] _particleStream;
    private readonly double[] _particleHead;
    private Mode _mode;
    private double _into;

    private OrbFogPlay(OrbFog fog)
    {
        _rig = fog.Rig;
        _steady = new Mode(fog.Steady, _rig.ControlRest);
        _faster = new Mode(fog.Faster, _rig.ControlRest);
        _controls = new double[_rig.ControlRest.Length];
        _capacity = Math.Max(_steady.Capacity, _faster.Capacity);
        _particleStream = new int[_capacity];
        _particleHead = new double[_capacity];
        _mode = _steady;
    }

    /// <summary>Gets the most particles a frame can hold.</summary>
    internal int Capacity => _capacity;

    /// <summary>Gets the particles on their way this frame.</summary>
    internal int Count { get; private set; }

    /// <summary>Gets the keyframes the walk has passed this frame.</summary>
    internal long Key { get; private set; }

    /// <summary>Gets the share of the step to the next keyframe played this frame, 0 to 1.</summary>
    internal double Into => _into;

    /// <summary>Gets the streams this frame plays.</summary>
    internal OrbStreams Streams => _mode.Streams;

    /// <summary>Creates the fog's play over its stored motion, before its first frame.</summary>
    /// <param name="fog">The fog's stored motion.</param>
    /// <returns>The play.</returns>
    internal static OrbFogPlay Create(OrbFog fog)
    {
        ArgumentNullException.ThrowIfNull(fog);
        return new OrbFogPlay(fog);
    }

    /// <summary>Gets a label of the idle ring: a keyframe's, or a particle's at its slot.</summary>
    /// <param name="key">The keyframes passed, less the particle's slot.</param>
    /// <returns>The label, 0 to <see cref="OrbMotionBake.IdleKeys"/> - 1.</returns>
    internal static int Label(long key) => (int)(((key % Labels) + Labels) % Labels);

    /// <summary>
    /// Moves the fog to a frame's pose: the fog rig on the pose's step and route (at rest when no step plays), and every
    /// particle at its slot of its stream, the step's share of the way to the next.
    /// </summary>
    /// <param name="pose">The frame's pose.</param>
    internal void Move(in OrbPose pose)
    {
        _mode = pose.Faster ? _faster : _steady;
        Key = pose.Key;
        _into = Math.Clamp(pose.Seconds / OrbGraph.KeySeconds, 0, 1);
        if (pose.Edge >= 0)
        {
            _rig.Evaluate(pose.Edge, pose.FogRoute, pose.Seconds, _controls);
        }
        else
        {
            Array.Clear(_controls);
        }

        _mode.Bend(_controls);
        Count = 0;
        OrbStreams streams = _mode.Streams;
        for (int stream = 0; stream < streams.Count; stream++)
        {
            int slots = streams.Slots(stream);
            for (int label = 0; label < Labels; label++)
            {
                if (!streams.Carries(stream, label))
                {
                    continue;
                }

                // The slots whose particle carries the label: (Key - slot) mod the ring is the label.
                for (int slot = Label(Key - label); slot < slots; slot += Labels)
                {
                    _particleStream[Count] = stream;
                    _particleHead[Count] = (slot + _into) * OrbStreams.PointsPerSlot;
                    Count++;
                }
            }
        }
    }

    /// <summary>Gets a particle's stream.</summary>
    /// <param name="particle">The particle, 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The stream.</returns>
    internal int Stream(int particle) => _particleStream[particle];

    /// <summary>Gets where a particle's head is along its stream, in points from its start.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The head's point, between two stored points as the step goes.</returns>
    internal double Head(int particle) => _particleHead[particle];

    /// <summary>
    /// Gets a particle's ribbon this frame: its head, then the stream's stored points behind it, each moved by the fog rig,
    /// with the stream's width there and how many frames of its way the place is behind the head. Behind the stream's
    /// start, the places are its start.
    /// </summary>
    /// <param name="particle">The particle.</param>
    /// <param name="ribbon">The ribbon: x, y, z, width and frames behind, <see cref="RibbonValues"/> for each of its <see cref="RibbonPlaces"/> places.</param>
    internal void Ribbon(int particle, Span<double> ribbon)
    {
        OrbStreams streams = _mode.Streams;
        int stream = _particleStream[particle];
        double head = _particleHead[particle];
        double last = streams.Last(stream);
        double top = Math.Ceiling(head);
        for (int place = 0, at = 0; place < RibbonPlaces; place++, at += RibbonValues)
        {
            double point = place == 0 ? head : Math.Max(0, top - place);
            streams.Read(stream, point, ribbon.Slice(at, OrbStreams.PointValues));
            _mode.Bend(stream, point / last, ribbon.Slice(at, 3));
            ribbon[at + 4] = (head - point) * FramesPerPoint;
        }
    }

    /// <summary>Gets whether a particle lands on a stream's end at a keyframe: the crust takes it in.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="key">The keyframe, counted as <see cref="Key"/>.</param>
    /// <returns>Whether it lands.</returns>
    internal bool Lands(int stream, long key) => _mode.Streams.Carries(stream, Label(key - _mode.Streams.Slots(stream)));

    /// <summary>Gets where a stream reaches the crust: its last point's direction from the centre, at rest.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="direction">The direction, a unit vector: x, y and z.</param>
    internal void End(int stream, Span<double> direction)
    {
        OrbStreams streams = _mode.Streams;
        int last = streams.Last(stream);
        double x = streams.Place(stream, last, 0);
        double y = streams.Place(stream, last, 1);
        double z = streams.Place(stream, last, 2);
        double n = Math.Sqrt((x * x) + (y * y) + (z * z));
        direction[0] = x / n;
        direction[1] = y / n;
        direction[2] = z / n;
    }

    /// <summary>
    /// Gets how hard the core is pushing now: as many particles as leave the core at each keyframe, smoothed over
    /// <see cref="DriveSeconds"/>, and between keyframes as far as the step has gone.
    /// </summary>
    /// <returns>The drive, about 1.</returns>
    internal double Drive()
    {
        double from = _mode.Drive[Label(Key)];
        return from + ((_mode.Drive[Label(Key + 1)] - from) * _into);
    }

    /// <summary>
    /// One mode's streams with their ties to the fog rig: each stream's knots, evenly along it, tied to the rig at rest,
    /// and the feeding heart's drive at each keyframe of the ring.
    /// </summary>
    private sealed class Mode
    {
        private readonly OrbSkin _skin;
        private readonly double[] _still;
        private readonly double[] _knots;
        private readonly double[] _reach;

        internal Mode(OrbStreams streams, ReadOnlySpan<float> controlRest)
        {
            Streams = streams;
            double[] knotRest = new double[streams.Count * Knots * 3];
            _reach = new double[streams.Count * Knots];
            for (int stream = 0; stream < streams.Count; stream++)
            {
                int last = streams.Last(stream);
                for (int knot = 0; knot < Knots; knot++)
                {
                    int point = (int)Math.Round((double)knot * last / (Knots - 1));
                    int at = ((stream * Knots) + knot) * 3;
                    double away = 0;
                    for (int axis = 0; axis < 3; axis++)
                    {
                        knotRest[at + axis] = streams.Place(stream, point, axis);
                        away += knotRest[at + axis] * knotRest[at + axis];
                    }

                    _reach[(stream * Knots) + knot] = Math.Min(1, Math.Sqrt(away) / OrbParticles.CrustRadius);
                }

                Capacity += ((streams.Slots(stream) + Labels - 1) / Labels) * Carried(streams, stream);
            }

            _skin = OrbSkin.Bind(knotRest, controlRest);
            _still = new double[knotRest.Length];
            _knots = new double[knotRest.Length];
            Drive = Drives(streams);
        }

        internal OrbStreams Streams { get; }

        internal int Capacity { get; }

        internal double[] Drive { get; }

        /// <summary>Moves the knots by the fog rig's control points, each as far as its reach from the centre.</summary>
        internal void Bend(ReadOnlySpan<double> controls)
        {
            _skin.Pose(_still, controls, _knots);
            for (int knot = 0; knot < _reach.Length; knot++)
            {
                for (int axis = knot * 3; axis < (knot * 3) + 3; axis++)
                {
                    _knots[axis] *= _reach[knot];
                }
            }
        }

        /// <summary>Moves a place of a stream by the fog rig, at its share of the stream's way: as the two knots either side.</summary>
        internal void Bend(int stream, double share, Span<double> place)
        {
            double t = share * (Knots - 1);
            int before = Math.Min((int)t, Knots - 2);
            double along = t - before;
            int at = ((stream * Knots) + before) * 3;
            for (int axis = 0; axis < 3; axis++)
            {
                place[axis] += _knots[at + axis] + ((_knots[at + 3 + axis] - _knots[at + axis]) * along);
            }
        }

        private static int Carried(OrbStreams streams, int stream) =>
            Enumerable.Range(0, Labels).Count(label => streams.Carries(stream, label));

        /// <summary>The heart's drive at each keyframe of the ring: the births there over the ring's average, smoothed round the ring until it repeats.</summary>
        private static double[] Drives(OrbStreams streams)
        {
            double[] births = new double[Labels];
            for (int stream = 0; stream < streams.Count; stream++)
            {
                for (int label = 0; label < births.Length; label++)
                {
                    births[label] += streams.Carries(stream, label) ? 1 : 0;
                }
            }

            double average = births.Average();
            double ease = 1 - Math.Exp(-OrbGraph.KeySeconds / DriveSeconds);
            double[] drive = new double[births.Length];
            double now = 1;
            for (int turn = 0; turn < 20; turn++)
            {
                for (int label = 0; label < births.Length; label++)
                {
                    now += ((births[label] / average) - now) * ease;
                    drive[label] = now;
                }
            }

            return drive;
        }
    }
}
