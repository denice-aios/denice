// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// One registered service: its type, how to build it, whether it is made once, whether the layer owns what it builds, and
/// the layer that holds it.
/// </summary>
internal sealed class Registration
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Registration"/> class.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <param name="make">Builds the service.</param>
    /// <param name="isShared">Whether it is made once (<see cref="Registrar.Shared{T}"/>) rather than on every request.</param>
    /// <param name="isOwned">Whether the layer disposes what it built and kept, when the layer ends.</param>
    /// <param name="owner">The layer that holds the registration.</param>
    internal Registration(Type type, Func<Resolver, object> make, bool isShared, bool isOwned, Layer owner)
    {
        Type = type;
        Make = make;
        IsShared = isShared;
        IsOwned = isOwned;
        Owner = owner;
    }

    /// <summary>
    /// Gets the service type.
    /// </summary>
    internal Type Type { get; }

    /// <summary>
    /// Gets the factory that builds the service.
    /// </summary>
    internal Func<Resolver, object> Make { get; }

    /// <summary>
    /// Gets a value indicating whether the service is made once.
    /// </summary>
    internal bool IsShared { get; }

    /// <summary>
    /// Gets a value indicating whether the layer disposes what it built and kept, when the layer ends. A service a test
    /// made itself and handed in stays the test's own.
    /// </summary>
    internal bool IsOwned { get; }

    /// <summary>
    /// Gets the layer that holds the registration.
    /// </summary>
    internal Layer Owner { get; }
}
