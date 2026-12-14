// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>Reads back the handles this assembly hands out, and only those.</summary>
internal static class OwnHandles
{
    /// <summary>Reads the native pointer a handle of one kind holds.</summary>
    /// <typeparam name="TKind">The handle's kind: the record this assembly made it as.</typeparam>
    /// <param name="handle">The handle.</param>
    /// <returns>The pointer.</returns>
    /// <exception cref="ArgumentException">The handle is not a <typeparamref name="TKind"/> this assembly made.</exception>
    internal static nint Pointer<TKind>(Handle? handle)
        where TKind : Handle<nint> =>
        handle is TKind kind ? kind.Value : throw new ArgumentException($"The handle is not a {typeof(TKind).Name} this assembly made.", nameof(handle));
}
