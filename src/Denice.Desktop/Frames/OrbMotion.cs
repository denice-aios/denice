// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Desktop.Boot;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored motion, embedded in the app as one file (orb-motion.bin) that <see cref="OrbMotionBake"/> writes ahead
/// of time: the rig and its motion graph (<see cref="OrbRig"/>) and the boot show's channels (<see cref="OrbOpening"/>).
/// Tim: "only the "key points" and formulas needed to quickly rerunder with high fedlity". The file is little-endian:
/// a four-byte mark, its version, then each part's counts and 32-bit floats in a fixed order.
/// </summary>
internal sealed class OrbMotion
{
    private const int Version = 1;
    private static readonly byte[] Mark = "DORB"u8.ToArray();
    private static readonly Lazy<OrbMotion> Embedded = new(() => Read(BootAssets.Read(BootAssets.OrbMotion)));

    private OrbMotion(OrbRig rig, OrbOpening opening)
    {
        Rig = rig;
        Opening = opening;
    }

    /// <summary>Gets the stored motion embedded in the app.</summary>
    internal static OrbMotion Stored => Embedded.Value;

    /// <summary>Gets the rig and its motion graph.</summary>
    internal OrbRig Rig { get; }

    /// <summary>Gets the boot show's channels.</summary>
    internal OrbOpening Opening { get; }

    /// <summary>Creates stored motion from its parts.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="opening">The boot show's channels.</param>
    /// <returns>The motion.</returns>
    internal static OrbMotion Create(OrbRig rig, OrbOpening opening)
    {
        ArgumentNullException.ThrowIfNull(rig);
        ArgumentNullException.ThrowIfNull(opening);
        return new OrbMotion(rig, opening);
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

            float[] controlRest = Floats(reader);
            float[] keyPose = Floats(reader);
            float[] keyTangent = Floats(reader);
            var edges = new OrbEdge[Count(reader)];
            for (int edge = 0; edge < edges.Length; edge++)
            {
                edges[edge] = new OrbEdge((OrbClip)reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            }

            OrbRig rig = OrbRig.Create(controlRest, keyPose, keyTangent, edges, Floats(reader), Floats(reader), Floats(reader));
            float[][] looks = Tracks(reader);
            float[][] jitter = Tracks(reader);
            float[][] spin = Tracks(reader);
            OrbOpening opening = OrbOpening.Create(looks, jitter, spin, Floats(reader));
            if (reader.BaseStream.Position != bytes.Length)
            {
                throw new InvalidDataException("The orb's stored motion has bytes past its end.");
            }

            return new OrbMotion(rig, opening);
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
            Write(writer, Rig.ControlRest);
            Write(writer, Rig.KeyPoses);
            Write(writer, Rig.KeyTangents);
            writer.Write(Rig.Edges.Length);
            foreach (OrbEdge edge in Rig.Edges)
            {
                writer.Write((int)edge.Clip);
                writer.Write(edge.From);
                writer.Write(edge.To);
                writer.Write(edge.FirstRoute);
                writer.Write(edge.Routes);
            }

            Write(writer, Rig.RouteSeconds);
            Write(writer, Rig.RouteMids);
            Write(writer, Rig.RouteMidTangents);
            Write(writer, Opening.Looks);
            Write(writer, Opening.Jitter);
            Write(writer, Opening.Spin);
            Write(writer, Opening.Shakes);
        }

        return stream.ToArray();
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
        var values = new float[Count(reader)];
        for (int at = 0; at < values.Length; at++)
        {
            values[at] = reader.ReadSingle();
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
        foreach (float value in values)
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
