// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog played from its stored motion (<see cref="OrbFog"/>): at a frame of the orb's walk through its keyframes, each
/// lane's particles where their trips have taken them, each keeping its last <see cref="Trail"/> places for its ribbon of
/// light, newest at <see cref="Head"/>. Each lane has <see cref="OrbFog.Passes"/> particles, one for each ring its trip can
/// span. Everything it gives is a function of the stored motion, the mode and the frame, so the fog at a frame is the same
/// however it got there: moved on frame by frame (each particle's newest place only) or rebuilt at once. Used by one thread
/// at a time.
/// </summary>
internal sealed class OrbFogPlay
{
    /// <summary>The places each particle keeps for its ribbon, newest first.</summary>
    internal const int Trail = OrbFlow.Trail;

    private const long LandingTicks = (long)(OrbFlow.LandingSeconds * OrbOpening.FramesPerSecond);

    private readonly OrbFog _fog;
    private readonly float[] _trail;
    private readonly long[] _start;
    private OrbFogLanes _lanes;
    private long _tick = long.MinValue;
    private bool _faster;

    private OrbFogPlay(OrbFog fog)
    {
        _fog = fog;
        _lanes = fog.Lanes;
        Count = Math.Max(fog.Lanes.Count, fog.FasterLanes.Count) * OrbFog.Passes;
        _trail = new float[Count * Trail * OrbFogLanes.Channels];
        _start = new long[Count];
    }

    /// <summary>Gets the fog's particles: <see cref="OrbFog.Passes"/> for each lane of the larger mode.</summary>
    internal int Count { get; }

    /// <summary>Gets the frame the fog stands at, or <see cref="long.MinValue"/> before its first.</summary>
    internal long Tick => _tick;

    /// <summary>Gets each particle's kept places, newest at <see cref="Head"/>: x, y, z and the width there, per place.</summary>
    internal ReadOnlySpan<float> Places => _trail;

    /// <summary>Gets the slot of each particle's newest place among its <see cref="Trail"/>.</summary>
    internal int Head => Slot(_tick);

    /// <summary>Creates the fog's play over its stored motion, before its first frame.</summary>
    /// <param name="fog">The stored fog.</param>
    /// <returns>The play.</returns>
    internal static OrbFogPlay Create(OrbFog fog)
    {
        ArgumentNullException.ThrowIfNull(fog);
        return new OrbFogPlay(fog);
    }

    /// <summary>Gets whether a particle is on its way to the crust now.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>Whether it is alive.</returns>
    internal bool Alive(int particle) => Lane(particle) < _lanes.Count && _tick - _start[particle] < _lanes.Trip[Lane(particle)];

    /// <summary>Gets how long a particle has been on its way.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The seconds since it left the core.</returns>
    internal double Age(int particle) => (_tick - _start[particle]) * OrbFlow.TickSeconds;

    /// <summary>Gets a particle's distance from the centre now.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The distance, in the orb's units.</returns>
    internal double Radius(int particle)
    {
        Vector4 place = MemoryMarshal.Cast<float, Vector4>(_trail)[(particle * Trail) + Head];
        return new Vector3(place.X, place.Y, place.Z).Length();
    }

    /// <summary>Gets whether a particle has broken away from its stream.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>Whether it strays.</returns>
    internal bool Stray(int particle) => Alive(particle) && _tick - _start[particle] >= _lanes.Strays[Lane(particle)];

    /// <summary>
    /// Gets where a particle was last taken in by the crust, if that was within <see cref="OrbFlow.LandingSeconds"/> of the
    /// frame: its direction from the centre, before the fog's turn, and the frame it landed.
    /// </summary>
    /// <param name="particle">The particle.</param>
    /// <param name="direction">The landing's direction, a unit vector: x, y and z.</param>
    /// <param name="tick">The landing's frame.</param>
    /// <returns>Whether it landed that recently.</returns>
    internal bool Landed(int particle, Span<double> direction, out long tick)
    {
        int lane = Lane(particle);
        tick = long.MinValue;
        if (_tick == long.MinValue || lane >= _lanes.Count)
        {
            return false;
        }

        // This pass's landing, or, while it is on its way, the last pass's.
        tick = _start[particle] + _lanes.Trip[lane];
        if (tick > _tick)
        {
            tick -= OrbFog.Passes * OrbFog.RingFrames;
        }

        if (tick <= _tick - LandingTicks)
        {
            return false;
        }

        _lanes.Landing(lane, direction);
        return true;
    }

    /// <summary>Gets how hard the core is pushing now: the stored push at the frame's place in the idle ring.</summary>
    /// <returns>The drive, about 1.</returns>
    internal double Drive() => _fog.Drive[(int)Ring(_tick)];

    /// <summary>
    /// Moves the fog to a frame of the walk: frame by frame from where it stands, or, when the frame is behind it, far
    /// ahead or in the other mode, rebuilt at once. Either way the fog at a frame is the same.
    /// </summary>
    /// <param name="tick">The frame.</param>
    /// <param name="faster">Whether the faster mode plays: the OS Reduce Motion setting is off.</param>
    internal void MoveToTick(long tick, bool faster)
    {
        tick = Math.Max(0, tick);
        if (tick == _tick && faster == _faster)
        {
            return;
        }

        if (_tick == long.MinValue || faster != _faster || tick < _tick || tick - _tick > Trail)
        {
            _faster = faster;
            _lanes = _fog.For(faster);
            Rebuild(tick);
            return;
        }

        while (_tick < tick)
        {
            Step(_tick + 1);
        }
    }

    private static int Lane(int particle) => particle / OrbFog.Passes;

    private static long Ring(long tick) => ((tick % OrbFog.RingFrames) + OrbFog.RingFrames) % OrbFog.RingFrames;

    private static int Slot(long tick) => (int)(((tick % Trail) + Trail) % Trail);

    /// <summary>Every particle's frame of the walk where its latest trip down its lane began, at or before a frame.</summary>
    private void Start(long tick)
    {
        for (int particle = 0; particle < Count; particle++)
        {
            int lane = Lane(particle);
            if (lane >= _lanes.Count)
            {
                _start[particle] = long.MinValue / 2;
                continue;
            }

            long born = _lanes.Born[lane];
            long since = tick - born;
            long rings = since >= 0 ? since / OrbFog.RingFrames : -((OrbFog.RingFrames - 1 - since) / OrbFog.RingFrames);
            int pass = particle % OrbFog.Passes;
            rings -= (((rings - pass) % OrbFog.Passes) + OrbFog.Passes) % OrbFog.Passes;
            _start[particle] = born + (rings * OrbFog.RingFrames);
        }
    }

    /// <summary>Rebuilds the fog at a frame: every living particle's places, back along its trip.</summary>
    private void Rebuild(long tick)
    {
        _tick = tick;
        Start(tick);
        Span<Vector4> trail = MemoryMarshal.Cast<float, Vector4>(_trail.AsSpan());
        for (int particle = 0; particle < Count; particle++)
        {
            if (!Alive(particle))
            {
                continue;
            }

            long frame = tick - _start[particle];
            for (int back = 0; back < Trail; back++)
            {
                trail[(particle * Trail) + Slot(tick - back)] = _lanes.Place(Lane(particle), frame - back);
            }
        }
    }

    /// <summary>
    /// One frame of the fog: a particle whose lane starts its next trip now starts down it, and each living particle gets
    /// its newest place; a particle just born keeps only its first.
    /// </summary>
    private void Step(long tick)
    {
        _tick = tick;
        Span<Vector4> trail = MemoryMarshal.Cast<float, Vector4>(_trail.AsSpan());
        ReadOnlySpan<int> trips = _lanes.Trip;
        int head = Slot(tick);
        int lanes = _lanes.Count * OrbFog.Passes;
        for (int particle = 0; particle < lanes; particle++)
        {
            if (tick - _start[particle] == OrbFog.Passes * OrbFog.RingFrames)
            {
                _start[particle] = tick;
            }

            long frame = tick - _start[particle];
            if (frame >= trips[particle / OrbFog.Passes])
            {
                continue;
            }

            Vector4 place = _lanes.Place(particle / OrbFog.Passes, frame);
            if (frame == 0)
            {
                trail.Slice(particle * Trail, Trail).Fill(place);
            }
            else
            {
                trail[(particle * Trail) + head] = place;
            }
        }
    }
}
