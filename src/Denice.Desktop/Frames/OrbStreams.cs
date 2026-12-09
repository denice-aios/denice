// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's stored stream paths (<see cref="OrbFog"/>), baked ahead from the approved flow (<see cref="OrbStreamBake"/>):
/// each stream is one particle's whole way out from the very centre to the crust, jagged and with its own changing width,
/// and the particles take turns on it. A stream is <see cref="Slots"/> slots long, one slot for each keyframe step of its
/// way (10 frames), and its path keeps <see cref="PointsPerSlot"/> points a slot, from its birth (the first point) to the
/// crust (the last). At each keyframe every particle on a stream moves one slot outward and the one behind takes its place;
/// which slots hold a particle follows the stream's labels: the particle at slot s at keyframe k carries the label
/// (k - s) mod <see cref="OrbMotionBake.IdleKeys"/>, and it is there when that label is one of the stream's. So the fog's
/// pose is the same at every turn of the idle ring while its light keeps flowing outward, and every particle still takes
/// its whole way. A stream breaks away from its current from a point on (<see cref="StrayFrom"/>) and is a little
/// brighter there. Points are stored as 16-bit numbers, a thousandth of the orb's unit for a place and a ten-thousandth for
/// a width.
/// </summary>
internal sealed class OrbStreams
{
    /// <summary>The points kept for each slot of a stream's way.</summary>
    internal const int PointsPerSlot = 4;

    /// <summary>The numbers stored for each point: x, y, z and the width there.</summary>
    internal const int PointValues = 4;

    /// <summary>The numbers stored for each stream: its slots, its labels and the point it breaks away from.</summary>
    internal const int StreamValues = 3;

    /// <summary>A stream's break-away point when it never breaks away.</summary>
    internal const short Never = short.MaxValue;

    /// <summary>The orb's units in one stored step of a place.</summary>
    internal const double PlaceStep = 1e-3;

    /// <summary>The width in one stored step of a width.</summary>
    internal const double WidthStep = 1e-4;

    private readonly short[] _streams;
    private readonly short[] _points;
    private readonly int[] _first;

    private OrbStreams(short[] streams, short[] points, int[] first)
    {
        _streams = streams;
        _points = points;
        _first = first;
    }

    /// <summary>Gets the streams.</summary>
    internal int Count => _first.Length;

    /// <summary>Gets each stream's slots, labels and break-away point, <see cref="StreamValues"/> for each.</summary>
    internal ReadOnlySpan<short> Streams => _streams;

    /// <summary>Gets every stream's points, stream after stream, <see cref="PointValues"/> for each.</summary>
    internal ReadOnlySpan<short> Points => _points;

    /// <summary>Creates streams from their stored parts, checking that they line up.</summary>
    /// <param name="streams">Each stream's slots, labels and break-away point.</param>
    /// <param name="points">Every stream's points.</param>
    /// <returns>The streams.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbStreams Create(short[] streams, short[] points)
    {
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentNullException.ThrowIfNull(points);
        int count = streams.Length / StreamValues;
        int[] first = new int[count];
        long total = 0;
        bool lined = count > 0 && streams.Length % StreamValues == 0;
        for (int stream = 0; lined && stream < count; stream++)
        {
            int slots = streams[stream * StreamValues];
            int labels = streams[(stream * StreamValues) + 1];
            lined = slots > 0 && labels > 0 && labels < 1 << OrbMotionBake.IdleKeys;
            first[stream] = (int)total;
            total += ((long)slots * PointsPerSlot) + 1;
            lined &= total * PointValues <= points.Length;
        }

        if (!lined || points.Length != total * PointValues)
        {
            throw new InvalidDataException("The orb's fog streams do not line up: their slots and points disagree.");
        }

        return new OrbStreams(streams, points, first);
    }

    /// <summary>Gets a stream's slots: its way's keyframe steps.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The slots.</returns>
    internal int Slots(int stream) => _streams[stream * StreamValues];

    /// <summary>Gets whether a label is one of a stream's: whether its particle is on the stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="label">The label, 0 to <see cref="OrbMotionBake.IdleKeys"/> - 1.</param>
    /// <returns>Whether the stream carries the label.</returns>
    internal bool Carries(int stream, int label) => (_streams[(stream * StreamValues) + 1] & (1 << label)) != 0;

    /// <summary>Gets the point a stream breaks away from its current, or <see cref="Never"/>.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The point.</returns>
    internal int StrayFrom(int stream) => _streams[(stream * StreamValues) + 2];

    /// <summary>Gets a stream's last point: the crust.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The point's index along the stream.</returns>
    internal int Last(int stream) => Slots(stream) * PointsPerSlot;

    /// <summary>Gets a point of a stream at rest, in the orb's units.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="point">The point's index along the stream.</param>
    /// <param name="axis">0, 1 or 2: x, y or z.</param>
    /// <returns>The coordinate.</returns>
    internal double Place(int stream, int point, int axis) => _points[((_first[stream] + point) * PointValues) + axis] * PlaceStep;

    /// <summary>Reads a place along a stream at rest, between its two stored points either side: x, y, z and the width there.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="point">The place, in points from the stream's start, up to its last.</param>
    /// <param name="place">The place's x, y and z in the orb's units, and its width.</param>
    internal void Read(int stream, double point, Span<double> place)
    {
        int before = Math.Min((int)point, Last(stream) - 1);
        double share = point - before;
        int at = (_first[stream] + before) * PointValues;
        for (int value = 0; value < PointValues; value++)
        {
            double step = value < 3 ? PlaceStep : WidthStep;
            double from = _points[at + value];
            place[value] = (from + ((_points[at + PointValues + value] - from) * share)) * step;
        }
    }
}
