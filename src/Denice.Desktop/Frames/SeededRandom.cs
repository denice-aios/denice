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

    /// <summary>
    /// Gets the next number in [0, 1) of a stream whose state the caller keeps, such as one of many streams kept in an
    /// array: the same numbers a <see cref="SeededRandom"/> made with that state as its seed gives.
    /// </summary>
    /// <param name="state">The stream's state, moved on by the draw.</param>
    /// <returns>The number.</returns>
    internal static double Next(ref uint state)
    {
        unchecked
        {
            state += 0x6D2B79F5;
            uint t = state;
            t = (t ^ (t >> 15)) * (t | 1);
            t ^= t + ((t ^ (t >> 7)) * (t | 61));
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }

    /// <summary>Mixes numbers into one seed (a 32-bit finaliser), so every stream drawn from a seed and its counters differs.</summary>
    /// <param name="seed">The seed.</param>
    /// <param name="first">The first counter, such as a particle.</param>
    /// <param name="second">The second counter, such as one of its lives.</param>
    /// <returns>The mixed seed.</returns>
    internal static uint Mix(uint seed, uint first, uint second)
    {
        unchecked
        {
            uint h = seed ^ (first * 0x9E3779B1u) ^ (second * 0x85EBCA77u);
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return h;
        }
    }

    /// <summary>Gets the next number in [0, 1).</summary>
    /// <returns>The number.</returns>
    internal double Next() => Next(ref _state);

    /// <summary>Gets the next number in [-0.5, 0.5).</summary>
    /// <returns>The number.</returns>
    internal double NextCentered() => Next() - 0.5;
}
