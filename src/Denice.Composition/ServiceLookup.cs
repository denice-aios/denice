// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// The one central service locator, built the way Landorphan's <c>IocServiceLocator</c> is: the locator is reached only
/// through its interfaces, <see cref="IServiceLookup"/> to get services and <see cref="IServiceLookupManager"/> to start it,
/// and these static methods are one-line forwards through them (<see cref="Get{T}"/> to
/// <see cref="IServiceLookup.Resolve{T}"/>, <see cref="All{T}"/> to <see cref="IServiceLookup.ResolveAll{T}"/>,
/// <see cref="Start"/> to <see cref="IServiceLookupManager.Start"/>, and <see cref="Run"/> to
/// <see cref="IServiceLookupManager.Run"/>). Production starts it once at the composition point;
/// every service is then built by the factories the <c>Register</c> methods wrote, with no reflection and no scanning. Its
/// public surface is fixed by DN0120: nothing but these forwards and <see cref="Instance"/> may be on it.
/// </summary>
public static class ServiceLookup
{
    // The process's one locator, held as its interfaces; nothing hands out its implementation type.
    private static readonly ILocator TheLocator = new Lookup();

    /// <summary>
    /// Gets the process's one locator, as its lookup.
    /// </summary>
    public static IServiceLookup Instance => TheLocator;

    /// <summary>
    /// Gets the process's locator as its test-layer side: the test helpers start production for a test process and put
    /// test layers on top of it through this, and read what production answers.
    /// </summary>
    internal static ITestLayers Process => TheLocator;

    /// <summary>
    /// Starts production. Called once, only by the composition point (<c>Program.Main</c>). Forwards to
    /// <see cref="IServiceLookupManager.Start"/>.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <returns>The locator's lookup, to get the first service from.</returns>
    /// <exception cref="InvalidOperationException">Start was already called in this process.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    public static IServiceLookup Start(Action<Registrar> register) => TheLocator.Start(register);

    /// <summary>
    /// Runs the app to production's end. Called once, only by the composition point (<c>Program.Main</c>). Forwards to
    /// <see cref="IServiceLookupManager.Run"/>, which says what it does.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <param name="app">The app; returns the exit code.</param>
    /// <param name="report">Hears production's end, before and after its services are disposed.</param>
    /// <returns>The exit code <paramref name="report"/> gives once production has ended.</returns>
    /// <exception cref="InvalidOperationException">Start or Run was already called in this process.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    public static int Run(Action<Registrar> register, Func<int> app, IShutdownReport report) =>
        TheLocator.Run(register, app, report);

    /// <summary>
    /// Gets a service from the current layer, at the point of use: hold it only in a local variable, never in a field or a
    /// static, so a swapped registration reaches the code on its next call. Forwards to
    /// <see cref="IServiceLookup.Resolve{T}"/>.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Start"/> has not completed.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// The service, or something it needs, is not registered, needs itself, or failed to build.
    /// </exception>
    public static T Get<T>()
        where T : class => TheLocator.Resolve<T>();

    /// <summary>
    /// Gets every item added for a type with <see cref="Registrar.Add{T}"/>, from the current layer, at the point of use.
    /// Hold the list only in a local variable, like a service from <see cref="Get{T}"/>. Forwards to
    /// <see cref="IServiceLookup.ResolveAll{T}"/>.
    /// </summary>
    /// <typeparam name="T">The type the items were added as.</typeparam>
    /// <returns>The items; empty when none were added.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Start"/> has not completed.</exception>
    public static IReadOnlyList<T> All<T>()
        where T : class => TheLocator.ResolveAll<T>();
}
