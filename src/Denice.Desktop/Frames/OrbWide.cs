// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Values stored as 16-bit steps of one scale (<see cref="OrbPacked"/>), with the values they stand for read back once.
/// </summary>
internal sealed class OrbWide
{
    private readonly short[] _steps;
    private readonly float[] _values;

    private OrbWide(short[] steps, float scale)
    {
        _steps = steps;
        Scale = scale;
        _values = OrbPacked.Widened(steps, scale);
    }

    /// <summary>Gets one step's size.</summary>
    internal float Scale { get; }

    /// <summary>Gets the stored steps.</summary>
    internal ReadOnlySpan<short> Steps => _steps;

    /// <summary>Gets the values the steps stand for.</summary>
    internal ReadOnlySpan<float> Values => _values;

    /// <summary>Gets how many values there are.</summary>
    internal int Length => _steps.Length;

    /// <summary>Stores values as 16-bit steps of the scale their largest fills.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The stored values.</returns>
    internal static OrbWide Of(ReadOnlySpan<double> values)
    {
        float scale = OrbPacked.ScaleOf(values, OrbPacked.Wide);
        return new OrbWide(OrbPacked.ToWide(values, scale), scale);
    }

    /// <summary>Takes stored steps and their scale, as read from the file.</summary>
    /// <param name="steps">The steps.</param>
    /// <param name="scale">One step's size.</param>
    /// <returns>The stored values.</returns>
    /// <exception cref="InvalidDataException">The scale is not a positive number.</exception>
    internal static OrbWide FromSteps(short[] steps, float scale)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return float.IsFinite(scale) && scale > 0 ? new OrbWide(steps, scale) : throw new InvalidDataException("The orb's stored motion has a scale that is not a positive number.");
    }
}
