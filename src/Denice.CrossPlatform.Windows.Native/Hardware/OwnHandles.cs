// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware;

/// <summary>Reads back the handles this assembly made and handed out, refusing any other handle.</summary>
internal static class OwnHandles
{
    /// <summary>Reads the state a handle this assembly made holds.</summary>
    /// <typeparam name="T">The state's type.</typeparam>
    /// <param name="handle">The handle.</param>
    /// <returns>The state.</returns>
    /// <exception cref="ArgumentException">The handle holds no <typeparamref name="T"/>.</exception>
    internal static T State<T>(Handle? handle)
        where T : class =>
        handle is not null && handle.TryValue<T>(out T? value) ? value : throw new ArgumentException(Refused(typeof(T).Name), nameof(handle));

    /// <summary>
    /// Reads the native pointer a handle of one kind holds. The handle's record type decides its kind, so a handle of
    /// another kind is refused even though it holds a pointer too.
    /// </summary>
    /// <typeparam name="TKind">The handle's kind.</typeparam>
    /// <param name="handle">The handle.</param>
    /// <returns>The pointer.</returns>
    /// <exception cref="ArgumentException">The handle is no <typeparamref name="TKind"/>.</exception>
    internal static nint Pointer<TKind>(Handle? handle)
        where TKind : Handle<nint> =>
        handle is TKind kind ? kind.Value : throw new ArgumentException(Refused(typeof(TKind).Name), nameof(handle));

    private static string Refused(string kind) => $"The handle is not a {kind} this assembly made.";
}
