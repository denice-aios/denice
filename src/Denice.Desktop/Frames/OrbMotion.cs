// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;
using Denice.Desktop.Boot;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored motion, embedded in the app as one file (orb-motion.bin) that <see cref="OrbMotionBake"/> writes ahead
/// of time, as two layers that can be laid over each other (Tim: "you know we have to be able to control the core and fog
/// (like logo) with the shell doing it's spin and work, right?  They must be overlayable."): the core and fog layer, its
/// motion graph (<see cref="OrbGraph"/>), its rig (<see cref="OrbRig"/>, the core's points, and the fog's routes as offsets
/// on its control points), the coin's turns at each of its keyframes (<see cref="LogoTurns"/>) and the fog's one set of
/// lanes (<see cref="OrbFogLanes"/>), which both modes play; and the shell layer, its own motion graph with its own idle
/// ring and its own rig. Each layer walks its own keyframes and routes; they are put together only as a frame is drawn,
/// so the file holds the two layers' sum, never their product. The boot show's channels (<see cref="OrbOpening"/>) are
/// shared: each layer reads its own share of the look from them at its own place. Tim: "only the "key points" and formulas needed to quickly rerunder with high fedlity". The
/// file is little-endian: a four-byte mark, its version, then each part's counts and numbers in a fixed order, kept small
/// (<see cref="OrbPacked"/>): the rigs' keyframes and the fog's first knots as 16-bit steps, the routes' bows and the fog's
/// changes from knot to knot as 8-bit steps.
/// </summary>
internal sealed class OrbMotion
{
    private const int Version = 4;
    private static readonly byte[] Mark = "DORB"u8.ToArray();
    private static readonly Lazy<OrbMotion> Embedded = new(() => Read(BootAssets.Read(BootAssets.OrbMotion)));

    private readonly float[] _logoTurns;

    private OrbMotion(OrbRig core, float[] logoTurns, OrbRig shell, OrbOpening opening, OrbFogLanes fog)
    {
        Graph = core.Graph;
        Core = core;
        _logoTurns = logoTurns;
        Shell = shell;
        Opening = opening;
        Fog = fog;
    }

    private delegate T ValueReader<out T>(ReadOnlySpan<byte> bytes);

    /// <summary>Gets the stored motion embedded in the app.</summary>
    internal static OrbMotion Stored => Embedded.Value;

    /// <summary>Gets the core and fog layer's motion graph.</summary>
    internal OrbGraph Graph { get; }

    /// <summary>Gets the shell layer's motion graph: its own keyframes and idle ring.</summary>
    internal OrbGraph ShellGraph => Shell.Graph;

    /// <summary>Gets the core and fog layer's rig: the core's points and the coin follow it, and the fog's routes are offsets on it.</summary>
    internal OrbRig Core { get; }

    /// <summary>Gets the coin's turns at each of the core layer's keyframes, in full turns.</summary>
    internal ReadOnlySpan<float> LogoTurns => _logoTurns;

    /// <summary>Gets the shell layer's rig: the crust's geographic shapes follow it.</summary>
    internal OrbRig Shell { get; }

    /// <summary>Gets the boot show's channels.</summary>
    internal OrbOpening Opening { get; }

    /// <summary>Gets the fog's one set of lanes, from the base design's flow; the faster mode plays it faster.</summary>
    internal OrbFogLanes Fog { get; }

    /// <summary>Creates stored motion from its layers.</summary>
    /// <param name="core">The core and fog layer's rig, over its motion graph.</param>
    /// <param name="logoTurns">The coin's turns at each of the core layer's keyframes.</param>
    /// <param name="shell">The shell layer's rig, over its own motion graph.</param>
    /// <param name="opening">The boot show's channels.</param>
    /// <param name="fog">The fog's lanes.</param>
    /// <returns>The motion.</returns>
    /// <exception cref="InvalidDataException">The coin's turns do not match the core layer's keyframes, or the layers' boot clips differ.</exception>
    internal static OrbMotion Create(OrbRig core, float[] logoTurns, OrbRig shell, OrbOpening opening, OrbFogLanes fog)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(logoTurns);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(opening);
        ArgumentNullException.ThrowIfNull(fog);
        int boot = core.Graph.FindEdge(OrbClip.Idle);
        bool lined = logoTurns.Length == core.Graph.KeyCount && logoTurns.All(float.IsFinite) && shell.Graph.FindEdge(OrbClip.Idle) == boot
            && Enumerable.Range(0, boot).All(edge => core.Graph.Edges[edge].Clip == shell.Graph.Edges[edge].Clip && core.Graph.Edges[edge].From == shell.Graph.Edges[edge].From);
        return lined
            ? new OrbMotion(core, logoTurns, shell, opening, fog)
            : throw new InvalidDataException("The orb's layers do not line up: the coin's turns or the layers' boot clips disagree.");
    }

    /// <summary>Reads stored motion from its file's bytes.</summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <returns>The motion.</returns>
    /// <exception cref="InvalidDataException">The bytes are not the orb's stored motion of this version.</exception>
    internal static OrbMotion Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, writable: false), Encoding.UTF8, leaveOpen: false);
            if (!reader.ReadBytes(Mark.Length).AsSpan().SequenceEqual(Mark) || reader.ReadInt32() != Version)
            {
                throw new InvalidDataException("The orb's stored motion is not of this version.");
            }

            int keys = Count(reader);
            OrbEdge[] edges = ReadEdges(reader);

            OrbRig core = ReadRig(reader, OrbGraph.Create(keys, edges));
            float[] logoTurns = Floats(reader);
            OrbRig shell = ReadRig(reader, ReadGraph(reader));
            float[][] looks = Tracks(reader);
            float[][] jitter = Tracks(reader);
            float[][] spin = Tracks(reader);
            OrbOpening opening = OrbOpening.Create(looks, jitter, spin, Floats(reader));
            OrbFogLanes fog = ReadFog(reader);
            if (reader.BaseStream.Position != bytes.Length)
            {
                throw new InvalidDataException("The orb's stored motion has bytes past its end.");
            }

            return Create(core, logoTurns, shell, opening, fog);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The orb's stored motion ends early.", exception);
        }
    }

    /// <summary>Gets the coin's turns at a time of a step of the core layer: evenly from its keyframe's to the next's.</summary>
    /// <param name="edge">The step, or -1 at rest.</param>
    /// <param name="seconds">The time into it.</param>
    /// <returns>The turns.</returns>
    internal double LogoTurn(int edge, double seconds)
    {
        if (edge < 0)
        {
            return 0;
        }

        OrbEdge step = Graph.Edges[edge];
        double share = Math.Clamp(seconds / OrbGraph.KeySeconds, 0, 1);
        return _logoTurns[step.From] + ((_logoTurns[step.To] - _logoTurns[step.From]) * share);
    }

    /// <summary>Writes the motion as its file's bytes.</summary>
    /// <returns>The bytes.</returns>
    internal byte[] Write()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Mark);
            writer.Write(Version);
            WriteGraph(writer, Graph);
            WriteRig(writer, Core);
            Write(writer, LogoTurns);
            WriteGraph(writer, ShellGraph);
            WriteRig(writer, Shell);
            Write(writer, Opening.Looks);
            Write(writer, Opening.Jitter);
            Write(writer, Opening.Spin);
            Write(writer, Opening.Shakes);
            WriteFog(writer, Fog);
        }

        return stream.ToArray();
    }

    private static OrbGraph ReadGraph(BinaryReader reader)
    {
        int keys = Count(reader);
        return OrbGraph.Create(keys, ReadEdges(reader));
    }

    private static OrbEdge[] ReadEdges(BinaryReader reader)
    {
        var edges = new OrbEdge[Count(reader)];
        for (int edge = 0; edge < edges.Length; edge++)
        {
            edges[edge] = new OrbEdge((OrbClip)reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        }

        return edges;
    }

    private static void WriteGraph(BinaryWriter writer, OrbGraph graph)
    {
        writer.Write(graph.KeyCount);
        writer.Write(graph.Edges.Length);
        foreach (OrbEdge edge in graph.Edges)
        {
            writer.Write((int)edge.Clip);
            writer.Write(edge.From);
            writer.Write(edge.To);
        }
    }

    private static OrbRig ReadRig(BinaryReader reader, OrbGraph graph)
    {
        float[] primaryRest = Floats(reader);
        OrbWide keyPose = ReadWide(reader);
        OrbWide keyTangent = ReadWide(reader);
        int routes = Count(reader);
        float[] bowScales = Floats(reader);
        return OrbRig.Create(graph, primaryRest, keyPose, keyTangent, routes, bowScales, Narrows(reader));
    }

    private static void WriteRig(BinaryWriter writer, OrbRig rig)
    {
        Write(writer, rig.PrimaryRest);
        WriteWide(writer, rig.StoredPoses);
        WriteWide(writer, rig.StoredTangents);
        writer.Write(rig.Routes);
        Write(writer, rig.BowScales);
        Write(writer, rig.Bows);
    }

    private static OrbFogLanes ReadFog(BinaryReader reader)
    {
        float scale = reader.ReadSingle();
        int[] lengths = Ints(reader);
        int[] births = Ints(reader);
        int[] strays = Ints(reader);
        short[] steps = Wides(reader);
        short[] firsts = Wides(reader);
        sbyte[] changes = Narrows(reader);
        return OrbFogLanes.FromChanges(scale, lengths, births, strays, steps, firsts, changes, Floats(reader));
    }

    private static void WriteFog(BinaryWriter writer, OrbFogLanes fog)
    {
        writer.Write(fog.Scale);
        Write(writer, fog.Lengths);
        Write(writer, fog.Births);
        Write(writer, fog.Strays);
        Write(writer, fog.Steps);
        Write(writer, fog.Firsts());
        Write(writer, fog.Changes());
        Write(writer, fog.Push);
    }

    private static OrbWide ReadWide(BinaryReader reader)
    {
        float scale = reader.ReadSingle();
        return OrbWide.FromSteps(Wides(reader), scale);
    }

    private static void WriteWide(BinaryWriter writer, OrbWide values)
    {
        writer.Write(values.Scale);
        Write(writer, values.Steps);
    }

    private static int Count(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        return count >= 0 && count <= reader.BaseStream.Length
            ? count
            : throw new InvalidDataException("The orb's stored motion has a count past its end.");
    }

    private static float[] Floats(BinaryReader reader) => Values(reader, sizeof(float), BinaryPrimitives.ReadSingleLittleEndian);

    private static int[] Ints(BinaryReader reader) => Values(reader, sizeof(int), BinaryPrimitives.ReadInt32LittleEndian);

    private static short[] Wides(BinaryReader reader) => Values(reader, sizeof(short), BinaryPrimitives.ReadInt16LittleEndian);

    private static sbyte[] Narrows(BinaryReader reader) => Values(reader, sizeof(sbyte), bytes => (sbyte)bytes[0]);

    private static T[] Values<T>(BinaryReader reader, int size, ValueReader<T> read)
    {
        int count = Count(reader);
        byte[] bytes = reader.ReadBytes(count * size);
        if (bytes.Length != count * size)
        {
            throw new EndOfStreamException();
        }

        var values = new T[count];
        for (int at = 0; at < count; at++)
        {
            values[at] = read(bytes.AsSpan(at * size, size));
        }

        return values;
    }

    private static float[][] Tracks(BinaryReader reader)
    {
        var tracks = new float[Count(reader)][];
        for (int track = 0; track < tracks.Length; track++)
        {
            tracks[track] = Floats(reader);
        }

        return tracks;
    }

    private static void Write(BinaryWriter writer, ReadOnlySpan<float> values)
    {
        writer.Write(values.Length);
        Span<byte> bytes = stackalloc byte[sizeof(float)];
        foreach (float value in values)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
            writer.Write(bytes);
        }
    }

    private static void Write(BinaryWriter writer, ReadOnlySpan<int> values)
    {
        writer.Write(values.Length);
        foreach (int value in values)
        {
            writer.Write(value);
        }
    }

    private static void Write(BinaryWriter writer, ReadOnlySpan<short> values)
    {
        writer.Write(values.Length);
        Span<byte> bytes = stackalloc byte[sizeof(short)];
        foreach (short value in values)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes, value);
            writer.Write(bytes);
        }
    }

    private static void Write(BinaryWriter writer, ReadOnlySpan<sbyte> values)
    {
        writer.Write(values.Length);
        foreach (sbyte value in values)
        {
            writer.Write(value);
        }
    }

    private static void Write(BinaryWriter writer, IReadOnlyList<float[]> tracks)
    {
        writer.Write(tracks.Count);
        foreach (float[] track in tracks)
        {
            Write(writer, track);
        }
    }
}
