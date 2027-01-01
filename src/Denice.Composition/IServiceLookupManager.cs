// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// The service locator's management, kept apart from its lookup (<see cref="IServiceLookup"/>): starting production, and
/// running the app on it to its end. Only the composition point starts the process's locator, through
/// <see cref="ServiceLookup.Start"/> or <see cref="ServiceLookup.Run"/> (DN0017).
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

    /// <summary>
    /// Runs the app, once: starts production as <see cref="Start"/> does, runs <paramref name="app"/>, and however it ends,
    /// returning or throwing, ends production on this thread (the app's main thread): every service production built and
    /// kept is disposed, newest first, each once, while production is still current, so a service's Dispose gets the same
    /// services it was built with. A Dispose that throws does not stop the others. <paramref name="report"/> hears just
    /// before the disposal and, with what was disposed and each Dispose that threw, once it is over; both while production
    /// still answers.
    /// </summary>
    /// <param name="registrations">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <param name="app">The app; returns the exit code.</param>
    /// <param name="report">Hears production's end, before and after its services are disposed.</param>
    /// <returns>The exit code <paramref name="report"/> gives once production has ended.</returns>
    /// <exception cref="InvalidOperationException">The locator was already started.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    int Run(Action<Registrar> registrations, Func<int> app, IShutdownReport report);
}
