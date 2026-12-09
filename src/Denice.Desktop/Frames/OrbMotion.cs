// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;
using Denice.Desktop.Boot;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored motion, embedded in the app as one file (orb-motion.bin) that <see cref="OrbMotionBake"/> writes ahead
/// of time: the motion graph (<see cref="OrbGraph"/>), the core rig and the shell rig (<see cref="OrbRig"/>), the fog's
/// rig and stream paths (<see cref="OrbFog"/>), and the boot show's channels (<see cref="OrbOpening"/>). Tim: "only the "key points" and formulas needed to quickly rerunder with high
/// fedlity". The file is little-endian: a four-byte mark, its version, then each part's counts and 32-bit floats in a fixed
/// order, the fog's streams in 16-bit numbers.
/// </summary>
internal sealed class OrbMotion
{
    private const int Version = 3;
    private static readonly byte[] Mark = "DORB"u8.ToArray();
    private static readonly Lazy<OrbMotion> Embedded = new(() => Read(BootAssets.Read(BootAssets.OrbMotion)));

    private OrbMotion(OrbGraph graph, OrbRig core, OrbRig shell, OrbFog fog, OrbOpening opening)
    {
        Graph = graph;
        Core = core;
        Shell = shell;
        Fog = fog;
        Opening = opening;
    }

    /// <summary>Gets the stored motion embedded in the app.</summary>
    internal static OrbMotion Stored => Embedded.Value;

    /// <summary>Gets the motion graph both rigs follow.</summary>
    internal OrbGraph Graph { get; }

    /// <summary>Gets the core rig: the core's points and the mark follow it.</summary>
    internal OrbRig Core { get; }

    /// <summary>Gets the shell rig: the sphere and the crust follow it.</summary>
    internal OrbRig Shell { get; }

    /// <summary>Gets the fog's rig and stream paths.</summary>
    internal OrbFog Fog { get; }

    /// <summary>Gets the boot show's channels.</summary>
    internal OrbOpening Opening { get; }

    /// <summary>Creates stored motion from its parts.</summary>
    /// <param name="core">The core rig.</param>
    /// <param name="shell">The shell rig, over the same motion graph.</param>
    /// <param name="fog">The fog's rig, over the same motion graph, and its streams.</param>
    /// <param name="opening">The boot show's channels.</param>
    /// <returns>The motion.</returns>
    /// <exception cref="InvalidDataException">The rigs follow different motion graphs.</exception>
    internal static OrbMotion Create(OrbRig core, OrbRig shell, OrbFog fog, OrbOpening opening)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(fog);
        ArgumentNullException.ThrowIfNull(opening);
        return core.Graph == shell.Graph && core.Graph == fog.Rig.Graph
            ? new OrbMotion(core.Graph, core, shell, fog, opening)
            : throw new InvalidDataException("The orb's rigs follow different motion graphs.");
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
            OrbFog fog = OrbFog.Create(ReadRig(reader, graph), ReadStreams(reader), ReadStreams(reader));
            float[][] looks = Tracks(reader);
            float[][] jitter = Tracks(reader);
            float[][] spin = Tracks(reader);
            OrbOpening opening = OrbOpening.Create(looks, jitter, spin, Floats(reader));
            if (reader.BaseStream.Position != bytes.Length)
            {
                throw new InvalidDataException("The orb's stored motion has bytes past its end.");
            }

            return new OrbMotion(graph, core, shell, fog, opening);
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
            WriteRig(writer, Fog.Rig);
            WriteStreams(writer, Fog.Steady);
            WriteStreams(writer, Fog.Faster);
            Write(writer, Opening.Looks);
            Write(writer, Opening.Jitter);
            Write(writer, Opening.Spin);
            Write(writer, Opening.Shakes);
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

    private static OrbStreams ReadStreams(BinaryReader reader)
    {
        short[] streams = Shorts(reader);
        return OrbStreams.Create(streams, Shorts(reader));
    }

    private static void WriteStreams(BinaryWriter writer, OrbStreams streams)
    {
        Write(writer, streams.Streams);
        Write(writer, streams.Points);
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

    private static short[] Shorts(BinaryReader reader)
    {
        int count = Count(reader);
        byte[] bytes = reader.ReadBytes(count * sizeof(short));
        if (bytes.Length != count * sizeof(short))
        {
            throw new EndOfStreamException();
        }

        var values = new short[count];
        for (int at = 0; at < count; at++)
        {
            values[at] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at * sizeof(short)));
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

    private static void Write(BinaryWriter writer, IReadOnlyList<float[]> tracks)
    {
        writer.Write(tracks.Count);
        foreach (float[] track in tracks)
        {
            Write(writer, track);
        }
    }
}
