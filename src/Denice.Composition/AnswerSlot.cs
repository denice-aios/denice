// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// A type's place among a layer's remembered answers (<see cref="Layer.Answer{T}"/>): a number given once, by
/// <see cref="AnswerSlots"/>, when the type is first used. That first use is <see cref="Layer.Remember{T}"/>, on the thread
/// that got the service, since a read for a type never remembered finds nothing; so the type's static storage is made
/// there, and a read on any thread after allocates nothing. Its static initialization only counts (DN0118 follows it).
/// </summary>
/// <typeparam name="T">The service type.</typeparam>
internal readonly struct AnswerSlot<T>
    where T : class
{
    /// <summary>Gets the type's place.</summary>
    internal static readonly AnswerSlot<T> Of = new(AnswerSlots.Next());

    private AnswerSlot(int index) => Index = index;

    /// <summary>Gets the place's number, from 0.</summary>
    internal int Index { get; }
}
