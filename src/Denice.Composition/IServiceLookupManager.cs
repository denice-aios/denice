// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// The service locator's management, kept apart from its lookup (<see cref="IServiceLookup"/>): starting production. Only
/// the composition point starts the process's locator, through <see cref="ServiceLookup.Start"/> (DN0017).
/// </summary>
public interface IServiceLookupManager
{
    /// <summary>
    /// Starts production, once: runs <paramref name="registrations"/>, locks production, and builds every registration once.
    /// A <see cref="Registrar.Shared{T}"/> is kept; an <see cref="Registrar.Each{T}"/> is disposed if disposable.
    /// </summary>
    /// <param name="registrations">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <returns>The locator's lookup, to get the first service from.</returns>
    /// <exception cref="InvalidOperationException">The locator was already started.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    IServiceLookup Start(Action<Registrar> registrations);
}
