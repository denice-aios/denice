// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's stored motion kept small (<see cref="OrbMotion"/>): numbers stored as whole steps of a scale instead of 32-bit
/// floats. Positions and widths take 16 bits (a step of the largest value over 32,767), a route's sideways bow takes
/// 8 bits (a step of the route's own largest bow over 127). Reading them back is a multiply, done many at a time with the
/// CPU's vector instructions (<see cref="Vector{T}"/>).
/// </summary>
internal static class OrbPacked
{
    /// <summary>The largest 16-bit step.</summary>
    internal const int Wide = short.MaxValue;

    /// <summary>The largest 8-bit step.</summary>
    internal const int Narrow = sbyte.MaxValue;

    /// <summary>Gets the scale whose largest step holds the largest of the values: one step's size.</summary>
    /// <param name="values">The values.</param>
    /// <param name="top">The largest step: <see cref="Wide"/> or <see cref="Narrow"/>.</param>
    /// <returns>The scale, 1 when every value is 0.</returns>
    internal static float ScaleOf(ReadOnlySpan<double> values, int top)
    {
        double largest = 0;
        foreach (double value in values)
        {
            largest = Math.Max(largest, Math.Abs(value));
        }

        // A hair over the largest over the top step, so rounding in single precision never reaches past the top.
        return largest > 0 ? (float)(largest / top * (1 + 1e-6)) : 1;
    }

    /// <summary>Stores values as 16-bit steps of a scale.</summary>
    /// <param name="values">The values.</param>
    /// <param name="scale">One step's size.</param>
    /// <returns>The steps.</returns>
    internal static short[] ToWide(ReadOnlySpan<double> values, float scale)
    {
        var steps = new short[values.Length];
        for (int at = 0; at < values.Length; at++)
        {
            steps[at] = (short)Math.Clamp(Math.Round(values[at] / scale), -Wide, Wide);
        }

        return steps;
    }

    /// <summary>Stores values as 8-bit steps of a scale into a span.</summary>
    /// <param name="values">The values.</param>
    /// <param name="scale">One step's size.</param>
    /// <param name="into">The steps.</param>
    internal static void ToNarrow(ReadOnlySpan<double> values, float scale, Span<sbyte> into)
    {
        for (int at = 0; at < values.Length; at++)
        {
            into[at] = (sbyte)Math.Clamp(Math.Round(values[at] / scale), -Narrow, Narrow);
        }
    }

    /// <summary>Reads 16-bit steps back as values: each step times the scale, many at a time.</summary>
    /// <param name="steps">The steps.</param>
    /// <param name="scale">One step's size.</param>
    /// <param name="into">The values, as many as the steps.</param>
    internal static void Widen(ReadOnlySpan<short> steps, float scale, Span<float> into)
    {
        int at = 0;
        if (Vector.IsHardwareAccelerated && steps.Length >= Vector<short>.Count)
        {
            var scaled = new Vector<float>(scale);
            int half = Vector<int>.Count;
            for (; at <= steps.Length - Vector<short>.Count; at += Vector<short>.Count)
            {
                Vector.Widen(new Vector<short>(steps[at..]), out Vector<int> low, out Vector<int> high);
                (Vector.ConvertToSingle(low) * scaled).CopyTo(into[at..]);
                (Vector.ConvertToSingle(high) * scaled).CopyTo(into[(at + half)..]);
            }
        }

        for (; at < steps.Length; at++)
        {
            into[at] = steps[at] * scale;
        }
    }

    /// <summary>Reads 16-bit steps back as values, as <see cref="Widen"/>, into a new array.</summary>
    /// <param name="steps">The steps.</param>
    /// <param name="scale">One step's size.</param>
    /// <returns>The values.</returns>
    internal static float[] Widened(ReadOnlySpan<short> steps, float scale)
    {
        var values = new float[steps.Length];
        Widen(steps, scale, values);
        return values;
    }
}
