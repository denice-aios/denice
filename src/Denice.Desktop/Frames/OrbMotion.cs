// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;
using Denice.Desktop.Boot;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored motion, embedded in the app as one file (orb-motion.bin) that <see cref="OrbMotionBake"/> writes ahead
/// of time: the motion graph (<see cref="OrbGraph"/>), the core rig and the shell rig (<see cref="OrbRig"/>), and the boot
/// show's channels (<see cref="OrbOpening"/>), and the fog's lanes (<see cref="OrbFog"/>), stored at half precision. Tim: "only the "key points" and formulas needed to quickly rerunder with high
/// fedlity". The file is little-endian: a four-byte mark, its version, then each part's counts and 32-bit floats (16-bit
/// for the fog) in a fixed order.
/// </summary>
internal sealed class OrbMotion
{
    private const int Version = 3;
    private static readonly byte[] Mark = "DORB"u8.ToArray();
    private static readonly Lazy<OrbMotion> Embedded = new(() => Read(BootAssets.Read(BootAssets.OrbMotion)));

    private OrbMotion(OrbGraph graph, OrbRig core, OrbRig shell, OrbOpening opening, OrbFog fog)
    {
        Graph = graph;
        Core = core;
        Shell = shell;
        Opening = opening;
        Fog = fog;
    }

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

    /// <summary>Gets the fog's lanes.</summary>
    internal OrbFog Fog { get; }

    /// <summary>Creates stored motion from its parts.</summary>
    /// <param name="core">The core rig.</param>
    /// <param name="shell">The shell rig, over the same motion graph.</param>
    /// <param name="opening">The boot show's channels.</param>
    /// <param name="fog">The fog's lanes.</param>
    /// <returns>The motion.</returns>
    /// <exception cref="InvalidDataException">The rigs follow different motion graphs.</exception>
    internal static OrbMotion Create(OrbRig core, OrbRig shell, OrbOpening opening, OrbFog fog)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(opening);
        ArgumentNullException.ThrowIfNull(fog);
        return core.Graph == shell.Graph
            ? new OrbMotion(core.Graph, core, shell, opening, fog)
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
            OrbFog fog = OrbFog.Create(Ints(reader), Ints(reader), Ints(reader), Ints(reader), Halves(reader), Halves(reader), Halves(reader));
            if (reader.BaseStream.Position != bytes.Length)
            {
                throw new InvalidDataException("The orb's stored motion has bytes past its end.");
            }

            return new OrbMotion(graph, core, shell, opening, fog);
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
            Write(writer, Fog.Phases);
            Write(writer, Fog.Frames);
            Write(writer, Fog.From);
            Write(writer, Fog.Steps);
            WriteHalves(writer, Fog.Places);
            WriteHalves(writer, Fog.Landings);
            WriteHalves(writer, Fog.Drives);
        }

        return stream.ToArray();
    }

    private static OrbRig ReadRig(BinaryReader reader, OrbGraph graph)
    {
        float[] primaryRest = Floats(reader);
        float[] keyPose = Floats(reader);
        float[] keyTangent = Floats(reader);
        int routes = Count(reader);
        return OrbRig.Create(graph, primaryRest, keyPose, keyTangent, routes, Floats(reader));
    }

    private static void WriteRig(BinaryWriter writer, OrbRig rig)
    {
        Write(writer, rig.PrimaryRest);
        Write(writer, rig.KeyPoses);
        Write(writer, rig.KeyTangents);
        writer.Write(rig.Routes);
        Write(writer, rig.RouteSamples);
    }

    private static int Count(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        return count >= 0 && count <= reader.BaseStream.Length / sizeof(float)
            ? count
            : throw new InvalidDataException("The orb's stored motion has a count past its end.");
    }

    private static float[] Floats(BinaryReader reader)
    {
        int count = Count(reader);
        byte[] bytes = reader.ReadBytes(count * sizeof(float));
        if (bytes.Length != count * sizeof(float))
        {
            throw new EndOfStreamException();
        }

        var values = new float[count];
        for (int at = 0; at < count; at++)
        {
            values[at] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(at * sizeof(float)));
        }

        return values;
    }

    private static int[] Ints(BinaryReader reader)
    {
        var values = new int[Count(reader)];
        for (int at = 0; at < values.Length; at++)
        {
            values[at] = reader.ReadInt32();
        }

        return values;
    }

    private static float[] Halves(BinaryReader reader)
    {
        int count = Count(reader);
        byte[] bytes = reader.ReadBytes(count * sizeof(ushort));
        if (bytes.Length != count * sizeof(ushort))
        {
            throw new EndOfStreamException();
        }

        var values = new float[count];
        for (int at = 0; at < count; at++)
        {
            values[at] = (float)BinaryPrimitives.ReadHalfLittleEndian(bytes.AsSpan(at * sizeof(ushort)));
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

    private static void Write(BinaryWriter writer, IReadOnlyList<float[]> tracks)
    {
        writer.Write(tracks.Count);
        foreach (float[] track in tracks)
        {
            Write(writer, track);
        }
    }

    private static void WriteHalves(BinaryWriter writer, ReadOnlySpan<float> values)
    {
        writer.Write(values.Length);
        Span<byte> bytes = stackalloc byte[sizeof(ushort)];
        foreach (float value in values)
        {
            BinaryPrimitives.WriteHalfLittleEndian(bytes, (Half)value);
            writer.Write(bytes);
        }
    }
}
