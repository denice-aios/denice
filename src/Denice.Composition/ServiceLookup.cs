// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;

namespace Denice.Composition;

/// <summary>
/// The one central lookup. Production starts it once at the composition point; every service is then built by the
/// factories the <c>Register</c> methods wrote, with no reflection and no scanning.
/// </summary>
public static class ServiceLookup
{
    // The process's one lookup, made on first use: not by a static initializer, so a path that must never allocate can
    // read it (Remembered) without running one.
    private static Lookup? process;

    /// <summary>
    /// Gets the process's one lookup. The test helpers reach it to start production for a test process and to put test
    /// layers on top of it.
    /// </summary>
    internal static Lookup Process => Volatile.Read(ref process) ?? Made();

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
    /// Gets a shared service already got from the current layer with <see cref="Get{T}"/>, before the path that asks for it
    /// started, with no registration of that layer's chain changed since: for a path that must never allocate (a real-time
    /// audio callback), which DN0118 checks, as it checks this. Hold it only in a local variable, like <see cref="Get{T}"/>.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException">The service was not got from the current layer before.</exception>
    [AllocationFree]
    public static T Remembered<T>()
        where T : class => (Volatile.Read(ref process) ?? throw new InvalidOperationException("ServiceLookup.Start has not completed.")).Known<T>();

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

    // Makes the process's lookup on its first use, once, whichever thread gets there first.
    private static Lookup Made()
    {
        _ = Interlocked.CompareExchange(ref process, new Lookup(), null);
        return process;
    }
}
