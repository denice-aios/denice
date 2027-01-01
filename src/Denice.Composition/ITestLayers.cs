// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// The test-layer side of the service locator, internal to the locator and the test assemblies its
/// <c>InternalsVisibleTo</c> grants (Denice.Tests and Denice.TestHelpers): start production for a test process, put test
/// layers on top of it, and read what production answers. Production code never sees it.
/// </summary>
internal interface ITestLayers
{
    /// <summary>
    /// Starts production for a test process, once: the same registrations and startup check the app runs, so a test that
    /// falls through gets exactly what the app would. Later calls do nothing.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <exception cref="InvalidOperationException">The app's own start already ran in this process.</exception>
    void StartForTests(Action<Registrar> register);

    /// <summary>
    /// Starts production for a test process, once, as <see cref="StartForTests(Action{Registrar})"/> does, then puts the
    /// test process's own layer on top of it: every test layer begins on it, and <paramref name="prepare"/> fakes on it
    /// what no test of the process may reach for real (the per-user data folder). Later calls do nothing.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <param name="prepare">Fakes, once, what the test process's own layer answers instead of production.</param>
    /// <exception cref="InvalidOperationException">The app's own start already ran in this process.</exception>
    void StartForTests(Action<Registrar> register, Action<Layer> prepare);

    /// <summary>
    /// Gets a service as production answers it, whatever test layer is current: what the real host is, read by test
    /// helpers that seed their fakes from it.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The production service.</returns>
    /// <exception cref="InvalidOperationException">Production has not started.</exception>
    T Production<T>()
        where T : class;

    /// <summary>
    /// Begins one test's layer on top of production, current for this flow of work until <see cref="End"/>.
    /// </summary>
    /// <param name="fallsThrough">
    /// Whether a service the test does not register is answered by production; when false, asking for one fails by name.
    /// </param>
    /// <returns>The test's layer.</returns>
    /// <exception cref="InvalidOperationException">
    /// The app's own start ran in this process, or a test that falls through began before production started.
    /// </exception>
    Layer Begin(bool fallsThrough);

    /// <summary>
    /// Begins one test's layer directly on production, below the test process's own layer, current for this flow of work
    /// until <see cref="End"/>. Services the test does not register are production's.
    /// </summary>
    /// <returns>The test's layer.</returns>
    /// <exception cref="InvalidOperationException">
    /// The app's own start ran in this process, or production has not started for tests.
    /// </exception>
    Layer BeginReal();

    /// <summary>
    /// Begins a test layer for the whole process: current for every flow of work that is in no test layer of its own,
    /// threads the operating system starts included (a native audio or render thread carries no flow of work). One at a
    /// time; for a test process that runs one scenario, such as a fixture child process. It sits directly on production,
    /// below the test process's own layer, because such a scenario runs the real platform.
    /// </summary>
    /// <param name="fallsThrough">
    /// Whether a service the test does not register is answered by production; when false, asking for one fails by name.
    /// </param>
    /// <returns>The test layer.</returns>
    /// <exception cref="InvalidOperationException">
    /// The app's own start ran in this process, a test layer for the whole process is already current, or a test that
    /// falls through began before production started.
    /// </exception>
    Layer BeginForProcess(bool fallsThrough);

    /// <summary>
    /// Ends a test's layer: everything the test layer built and kept is disposed while the layer is still current, so a
    /// service's Dispose gets the same services it was built with, and then the flow of work returns to the layer below it.
    /// </summary>
    /// <param name="layer">The layer a <c>Begin</c> returned.</param>
    /// <exception cref="AggregateException">
    /// A service's Dispose threw: every other service was still disposed and the layer still ended; each error is inside.
    /// </exception>
    void End(Layer layer);
}
