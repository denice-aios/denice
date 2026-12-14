// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native.Hardware;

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
}
