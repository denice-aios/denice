// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// The one central lookup. Production starts it once at the composition point; every service is then built by the
/// factories the <c>Register</c> methods wrote, with no reflection and no scanning.
/// </summary>
public static class ServiceLookup
{
    /// <summary>
    /// Gets the process's one lookup. The test helpers reach it to start production for a test process and to put test
    /// layers on top of it.
    /// </summary>
    internal static Lookup Process { get; } = new();

    /// <summary>
    /// Starts production. Called once, only by the composition point (<c>Program.Main</c>). Runs
    /// <paramref name="register"/>, locks production, and builds every registration once: a
    /// <see cref="Registrar.Shared{T}"/> is kept, an <see cref="Registrar.Each{T}"/> is disposed if disposable.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <returns>A resolver to get the first service from.</returns>
    /// <exception cref="InvalidOperationException">Start was already called in this process.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    public static Resolver Start(Action<Registrar> register) => Process.Start(register);

    /// <summary>
    /// Gets a service from the current layer, at the point of use: hold it only in a local variable, never in a field or a
    /// static, so a swapped registration reaches the code on its next call. A shared service already handed out is
    /// handed back with no lock, through the lookup's remembered path, which is [AllocationFree] (DN0118 checks it).
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Start"/> has not completed.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// The service, or something it needs, is not registered, needs itself, or failed to build.
    /// </exception>
    public static T Get<T>()
        where T : class => Process.Fast<T>();

    /// <summary>
    /// Gets every item added for a type with <see cref="Registrar.Add{T}"/>, from the current layer, at the point of use:
    /// production's first, then each test layer's on top, each in the order it was added. Hold the list only in a local
    /// variable, like a service from <see cref="Get{T}"/>.
    /// </summary>
    /// <typeparam name="T">The type the items were added as.</typeparam>
    /// <returns>The items; empty when none were added.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Start"/> has not completed.</exception>
    public static IReadOnlyList<T> All<T>()
        where T : class => Process.AllOf<T>();
}
