// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text.Json;
using Denice.Desktop.Boot;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The Adaptive AI Enterprise mark the orb's core becomes, read from its one file (aaie-mark.json): each traced point at
/// -1..1 across the mark, y up, in the orb's light for its colour. The points are shuffled once with the approved orb's
/// seed, so every part of the mark draws from every part of the core.
/// </summary>
internal sealed class OrbMark
{
    private const uint ShuffleSeed = 3;
    private static readonly Lazy<OrbMark> Embedded = new(Load);
    private readonly MarkPoint[] _points;

    private OrbMark(MarkPoint[] points) => _points = points;

    /// <summary>Gets the AAIE mark embedded in the app.</summary>
    internal static OrbMark Aaie => Embedded.Value;

    /// <summary>Gets the number of points.</summary>
    internal int Count => _points.Length;

    /// <summary>Gets a point, in shuffled order.</summary>
    /// <param name="index">The point's index, from zero.</param>
    /// <returns>The point.</returns>
    internal MarkPoint this[int index] => _points[index];

    /// <summary>Reads the mark from its embedded file.</summary>
    /// <returns>The mark.</returns>
    /// <exception cref="InvalidDataException">The file is not a mark: a point's colour has no light, or a point is malformed.</exception>
    internal static OrbMark Load()
    {
        using JsonDocument data = BootAssets.ReadJson(BootAssets.Mark);
        return Read(data.RootElement);
    }

    /// <summary>Reads a mark: its centre and half-width in trace units, each colour's light, and its points.</summary>
    /// <param name="mark">The mark's JSON object.</param>
    /// <returns>The mark, shuffled.</returns>
    /// <exception cref="InvalidDataException">A point's colour has no light, or a point is malformed.</exception>
    internal static OrbMark Read(JsonElement mark)
    {
        double centre = BootAssets.Number(mark, "centre");
        double half = BootAssets.Number(mark, "half");
        if (!(half > 0) || !mark.TryGetProperty("light", out JsonElement light) || !mark.TryGetProperty("points", out JsonElement points) || points.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The mark file has no light or no points.");
        }

        var read = new MarkPoint[points.GetArrayLength()];
        int index = 0;
        foreach (JsonElement point in points.EnumerateArray())
        {
            if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 3 || point[0].GetString() is not { } colour)
            {
                throw new InvalidDataException("A mark point is not [colour, x, y].");
            }

            read[index++] = new MarkPoint((float)((point[1].GetDouble() - centre) / half), (float)((point[2].GetDouble() - centre) / half), ReadLight(light, colour));
        }

        Shuffle(read);
        return new OrbMark(read);
    }

    private static SKColor ReadLight(JsonElement light, string colour)
    {
        if (!light.TryGetProperty(colour, out JsonElement rgb) || rgb.ValueKind != JsonValueKind.Array || rgb.GetArrayLength() != 3)
        {
            throw new InvalidDataException($"The mark's colour '{colour}' has no light.");
        }

        return new SKColor(rgb[0].GetByte(), rgb[1].GetByte(), rgb[2].GetByte());
    }

    private static void Shuffle(MarkPoint[] points)
    {
        var random = new SeededRandom(ShuffleSeed);
        for (int index = points.Length - 1; index > 0; index--)
        {
            int other = (int)Math.Floor(random.Next() * (index + 1));
            (points[index], points[other]) = (points[other], points[index]);
        }
    }

    /// <summary>One point of the mark.</summary>
    /// <param name="X">The horizontal position, -1..1 across the mark.</param>
    /// <param name="Y">The vertical position, -1..1 across the mark, from the trace's top.</param>
    /// <param name="Light">The point's light in the orb.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct MarkPoint(float X, float Y, SKColor Light);
}
