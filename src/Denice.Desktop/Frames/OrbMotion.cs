// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;
using Denice.Desktop.Boot;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored motion, embedded in the app as one file (orb-motion.bin) that <see cref="OrbMotionBake"/> writes ahead
/// of time: the motion graph (<see cref="OrbGraph"/>), the core rig and the shell rig (<see cref="OrbRig"/>), the boot
/// show's channels (<see cref="OrbOpening"/>), and the fog's lanes for the base design and the faster mode
/// (<see cref="OrbFogLanes"/>). Tim: "only the "key points" and formulas needed to quickly rerunder with high fedlity". The
/// file is little-endian: a four-byte mark, its version, then each part's counts and numbers in a fixed order, kept small
/// (<see cref="OrbPacked"/>): the rigs' keyframes and the fog's first knots as 16-bit steps, the routes' bows and the fog's
/// changes from knot to knot as 8-bit steps.
/// </summary>
internal sealed class OrbMotion
{
    private const int Version = 3;
    private static readonly byte[] Mark = "DORB"u8.ToArray();
    private static readonly Lazy<OrbMotion> Embedded = new(() => Read(BootAssets.Read(BootAssets.OrbMotion)));

    private OrbMotion(OrbGraph graph, OrbRig core, OrbRig shell, OrbOpening opening, OrbFogLanes baseFog, OrbFogLanes fasterFog)
    {
        Graph = graph;
        Core = core;
        Shell = shell;
        Opening = opening;
        BaseFog = baseFog;
        FasterFog = fasterFog;
    }

    private delegate T ValueReader<out T>(ReadOnlySpan<byte> bytes);

    /// <summary>Gets the stored motion embedded in the app.</summary>
    internal static OrbMotion Stored => Embedded.Value;

    /// <summary>Gets the motion graph both rigs follow.</summary>
    internal OrbGraph Graph { get; }

    /// <summary>Gets the core rig: the core's points and the mark follow it.</summary>
    internal OrbRig Core { get; }

    /// <summary>Gets the shell rig: the sphere and the crust follow it.</summary>
    internal OrbRig Shell { get; }

    /// <summary>Gets the boot show's channels.</summary>
    internal OrbOpening Opening { get; }

    /// <summary>Gets the fog's lanes in the base design, which keeps each particle's sudden changes to 3 a second.</summary>
    internal OrbFogLanes BaseFog { get; }

    /// <summary>Gets the fog's lanes in the faster mode, played while the OS Reduce Motion setting is off.</summary>
    internal OrbFogLanes FasterFog { get; }

    /// <summary>Creates stored motion from its parts.</summary>
    /// <param name="core">The core rig.</param>
    /// <param name="shell">The shell rig, over the same motion graph.</param>
    /// <param name="opening">The boot show's channels.</param>
    /// <param name="baseFog">The fog's lanes in the base design.</param>
    /// <param name="fasterFog">The fog's lanes in the faster mode.</param>
    /// <returns>The motion.</returns>
    /// <exception cref="InvalidDataException">The rigs follow different motion graphs.</exception>
    internal static OrbMotion Create(OrbRig core, OrbRig shell, OrbOpening opening, OrbFogLanes baseFog, OrbFogLanes fasterFog)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(opening);
        ArgumentNullException.ThrowIfNull(baseFog);
        ArgumentNullException.ThrowIfNull(fasterFog);
        return core.Graph == shell.Graph
            ? new OrbMotion(core.Graph, core, shell, opening, baseFog, fasterFog)
            : throw new InvalidDataException("The orb's two rigs follow different motion graphs.");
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
            var edges = new OrbEdge[Count(reader)];
            for (int edge = 0; edge < edges.Length; edge++)
            {
                edges[edge] = new OrbEdge((OrbClip)reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            }

            OrbGraph graph = OrbGraph.Create(keys, edges);
            OrbRig core = ReadRig(reader, graph);
            OrbRig shell = ReadRig(reader, graph);
            float[][] looks = Tracks(reader);
            float[][] jitter = Tracks(reader);
            float[][] spin = Tracks(reader);
            OrbOpening opening = OrbOpening.Create(looks, jitter, spin, Floats(reader));
            OrbFogLanes baseFog = ReadFog(reader);
            OrbFogLanes fasterFog = ReadFog(reader);
            if (reader.BaseStream.Position != bytes.Length)
            {
                throw new InvalidDataException("The orb's stored motion has bytes past its end.");
            }

            return new OrbMotion(graph, core, shell, opening, baseFog, fasterFog);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The orb's stored motion ends early.", exception);
        }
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
            writer.Write(Graph.KeyCount);
            writer.Write(Graph.Edges.Length);
            foreach (OrbEdge edge in Graph.Edges)
            {
                writer.Write((int)edge.Clip);
                writer.Write(edge.From);
                writer.Write(edge.To);
            }

            WriteRig(writer, Core);
            WriteRig(writer, Shell);
            Write(writer, Opening.Looks);
            Write(writer, Opening.Jitter);
            Write(writer, Opening.Spin);
            Write(writer, Opening.Shakes);
            WriteFog(writer, BaseFog);
            WriteFog(writer, FasterFog);
        }

        return stream.ToArray();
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
