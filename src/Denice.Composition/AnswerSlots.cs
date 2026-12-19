// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;

namespace Denice.Composition;

/// <summary>Gives each <see cref="AnswerSlot{T}"/> its number.</summary>
internal static class AnswerSlots
{
    private static int given;

    /// <summary>Gives the next number.</summary>
    /// <returns>The number, from 0.</returns>
    [AllocationFree]
    internal static int Next() => Interlocked.Increment(ref given) - 1;
}
