// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>Reads back the handles this assembly hands out, and only those.</summary>
internal static class OwnHandles
{
    /// <summary>Reads the state a handle holds.</summary>
    /// <typeparam name="T">The state's type.</typeparam>
    /// <param name="handle">The handle.</param>
    /// <returns>The state.</returns>
    /// <exception cref="ArgumentException">The handle does not hold a <typeparamref name="T"/> this assembly made.</exception>
    internal static T State<T>(Handle? handle)
        where T : class =>
        handle is not null && handle.TryValue<T>(out T? value) ? value : throw new ArgumentException($"The handle is not a {typeof(T).Name} this assembly made.", nameof(handle));

    /// <summary>Reads the native pointer a handle of one kind holds.</summary>
    /// <typeparam name="TKind">The handle's kind: the record this assembly made it as.</typeparam>
    /// <param name="handle">The handle.</param>
    /// <returns>The pointer.</returns>
    /// <exception cref="ArgumentException">The handle is not a <typeparamref name="TKind"/> this assembly made.</exception>
    internal static nint Pointer<TKind>(Handle? handle)
        where TKind : Handle<nint> =>
        Value<TKind, nint>(handle);

    /// <summary>Reads the data a handle of one kind holds.</summary>
    /// <typeparam name="TKind">The handle's kind: the record this assembly made it as.</typeparam>
    /// <typeparam name="T">The data's type.</typeparam>
    /// <param name="handle">The handle.</param>
    /// <returns>The data.</returns>
    /// <exception cref="ArgumentException">The handle is not a <typeparamref name="TKind"/> this assembly made.</exception>
    internal static T Value<TKind, T>(Handle? handle)
        where TKind : Handle<T>
        where T : notnull =>
        handle is TKind kind ? kind.Value : throw new ArgumentException($"The handle is not a {typeof(TKind).Name} this assembly made.", nameof(handle));
}
