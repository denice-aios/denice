// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// Reads back an object this library handed out as one of its public interfaces (a connection, a capture context, a
/// recording) as the class that made it.
/// </summary>
internal static class MadeHere
{
    /// <summary>Returns the object as the class this library made it as.</summary>
    /// <typeparam name="T">The class.</typeparam>
    /// <param name="value">The object a caller passed back.</param>
    /// <param name="name">The parameter's name, for the exception.</param>
    /// <returns>The object.</returns>
    /// <exception cref="ArgumentException">The object was not made by this library.</exception>
    internal static T As<T>(object value, string name)
        where T : class =>
        value as T ?? throw new ArgumentException($"The {typeof(T).Name} was not made by this library.", name);
}
