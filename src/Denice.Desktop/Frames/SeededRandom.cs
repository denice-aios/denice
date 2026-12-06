// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's seeded random numbers (mulberry32, as the approved orb, denice-orb.js, draws them): the same seed gives the
/// same numbers on every system, so every orb is the same orb. Not for security. Not thread-safe.
/// </summary>
internal sealed class SeededRandom
{
    private uint _state;

    /// <summary>Initializes a new instance of the <see cref="SeededRandom"/> class.</summary>
    /// <param name="seed">The seed.</param>
    internal SeededRandom(uint seed) => _state = seed;

    /// <summary>Gets the next number in [0, 1).</summary>
    /// <returns>The number.</returns>
    internal double Next()
    {
        unchecked
        {
            _state += 0x6D2B79F5;
            uint t = _state;
            t = (t ^ (t >> 15)) * (t | 1);
            t ^= t + ((t ^ (t >> 7)) * (t | 61));
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }

    /// <summary>Gets the next number in [-0.5, 0.5).</summary>
    /// <returns>The number.</returns>
    internal double NextCentered() => Next() - 0.5;
}
