// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// The one central lookup. Production starts it once at the composition point; every service is then built by the
/// factories the <c>Register</c> methods wrote, with no reflection and no scanning.
/// </summary>
public static class ServiceLookup
{
    private static readonly Lookup Process = new();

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
    /// Gets a service from the current layer.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Start"/> has not completed.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// The service, or something it needs, is not registered, needs itself, or failed to build.
    /// </exception>
    public static T Get<T>()
        where T : class => Process.Get<T>();
}
