// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Denice.Composition;

/// <summary>
/// The lookup behind <see cref="ServiceLookup"/>: production's layer, started once, the startup check, and the test
/// layers a test puts on top of production. It is an instance so each unit test can start its own; the process has
/// exactly one, held by <see cref="ServiceLookup"/>.
/// </summary>
internal sealed class Lookup : Resolver
{
    private const int NotStarted = 0;
    private const int StartedByTheApp = 1;
    private const int StartedForTests = 2;

    private readonly AsyncLocal<Layer?> test = new();
    private int started;
    private Layer? production;
    private Layer? processTests;
    private Layer? wholeProcess;
    private bool testing;

    /// <summary>
    /// Gets the layer a request starts at: the test layer this flow of work is in, else the test layer for the whole
    /// process (which threads the operating system starts see), else the test process's own layer, else production.
    /// </summary>
    private Layer Current
    {
        get
        {
            Layer? layer = Volatile.Read(ref testing) ? TestOrProduction : Volatile.Read(ref production);
            return layer ?? throw new InvalidOperationException(
                "ServiceLookup.Start has not completed: call it once at the composition point before getting a service.");
        }
    }

    /// <summary>
    /// Gets the test layer this flow of work is in, else the one for the whole process, else the test process's own layer,
    /// else production; null before production starts.
    /// </summary>
    private Layer? TestOrProduction => test.Value ?? Volatile.Read(ref wholeProcess) ?? ProcessTestsOrProduction;

    /// <summary>
    /// Gets the test process's own layer on top of production, else production; null before production starts.
    /// </summary>
    private Layer? ProcessTestsOrProduction => Volatile.Read(ref processTests) ?? Volatile.Read(ref production);

    /// <summary>
    /// Starts production: runs <paramref name="register"/>, locks production, and builds every registration once.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <returns>The lookup, to get the first service from.</returns>
    /// <exception cref="InvalidOperationException">Start was already called on this lookup.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    internal Resolver Start(Action<Registrar> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        if (Interlocked.CompareExchange(ref started, StartedByTheApp, NotStarted) != NotStarted)
        {
            throw new InvalidOperationException(
                "ServiceLookup.Start was already called: production starts once, at the composition point.");
        }

        Volatile.Write(ref production, Build(register));
        return this;
    }

    /// <summary>
    /// Starts production for a test process, once: the same registrations and startup check the app runs, so a test that
    /// falls through gets exactly what the app would. Later calls do nothing.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <exception cref="InvalidOperationException">The app's own <see cref="Start"/> already ran in this process.</exception>
    internal void StartForTests(Action<Registrar> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        StartOnce(register, prepare: null);
    }

    /// <summary>
    /// Starts production for a test process, once, as <see cref="StartForTests(Action{Registrar})"/> does, then puts the
    /// test process's own layer on top of it: every test layer begins on it, and <paramref name="prepare"/> fakes on it
    /// what no test of the process may reach for real (the per-user data folder). Later calls do nothing.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <param name="prepare">Fakes, once, what the test process's own layer answers instead of production.</param>
    /// <exception cref="InvalidOperationException">The app's own <see cref="Start"/> already ran in this process.</exception>
    internal void StartForTests(Action<Registrar> register, Action<Layer> prepare)
    {
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(prepare);
        StartOnce(register, prepare);
    }

    /// <summary>
    /// Gets a service as production answers it, whatever test layer is current: what the real host is, read by test
    /// helpers that seed their fakes from it.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The production service.</returns>
    /// <exception cref="InvalidOperationException">Production has not started.</exception>
    internal T Production<T>()
        where T : class =>
        (T)new Resolution(Volatile.Read(ref production) ?? throw new InvalidOperationException(
            "Production has not started, so there is no real service to read.")).Answer(typeof(T));

    /// <summary>
    /// Begins one test's layer on top of production, current for this flow of work until <see cref="End"/>.
    /// </summary>
    /// <param name="fallsThrough">
    /// Whether a service the test does not register is answered by production; when false, asking for one fails by name.
    /// </param>
    /// <returns>The test's layer.</returns>
    /// <exception cref="InvalidOperationException">
    /// The app's own <see cref="Start"/> ran in this process, or a test that falls through began before production started.
    /// </exception>
    internal Layer Begin(bool fallsThrough)
    {
        Layer layer = NewTestLayer(TestOrProduction, fallsThrough);
        test.Value = layer;
        return layer;
    }

    /// <summary>
    /// Begins one test's layer directly on production, below the test process's own layer, current for this flow of work
    /// until <see cref="End"/>. Services the test does not register are production's.
    /// </summary>
    /// <returns>The test's layer.</returns>
    /// <exception cref="InvalidOperationException">
    /// The app's own <see cref="Start"/> ran in this process, or production has not started for tests.
    /// </exception>
    internal Layer BeginReal()
    {
        Layer layer = NewTestLayer(Volatile.Read(ref production), fallsThrough: true);
        test.Value = layer;
        return layer;
    }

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
    /// The app's own <see cref="Start"/> ran in this process, a test layer for the whole process is already current, or
    /// a test that falls through began before production started.
    /// </exception>
    internal Layer BeginForProcess(bool fallsThrough)
    {
        Layer layer = NewTestLayer(Volatile.Read(ref production), fallsThrough);
        return Interlocked.CompareExchange(ref wholeProcess, layer, null) is null
            ? layer
            : throw new InvalidOperationException("A test layer for the whole process is already current; end it first.");
    }

    /// <summary>
    /// Ends a test's layer: everything the test layer built and kept is disposed while the layer is still current, so a
    /// service's Dispose gets the same services it was built with, and then the flow of work returns to the layer below it.
    /// </summary>
    /// <param name="layer">The layer <see cref="Begin"/> returned.</param>
    /// <exception cref="AggregateException">
    /// A service's Dispose threw: every other service was still disposed and the layer still ended; each error is inside.
    /// </exception>
    internal void End(Layer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ServiceDisposal disposal = layer.End();
        if (ReferenceEquals(test.Value, layer))
        {
            // A test layer below this one (a test that began inside another) becomes current again; production and the
            // test process's own layer are never held as a flow's test layer.
            test.Value = layer.Below is { Depth: > 0 } below && !ReferenceEquals(below, Volatile.Read(ref processTests)) ? below : null;
        }

        _ = Interlocked.CompareExchange(ref wholeProcess, null, layer);
        if (disposal.Failures.Count > 0)
        {
            throw new AggregateException(
                $"{disposal.Failures.Count} of the {disposal.Disposed} services the test layer disposed threw: {string.Join(", ", disposal.Failures.Select(failure => failure.Service.Name))}.",
                disposal.Failures.Select(failure => failure.Error));
        }
    }

    /// <summary>
    /// Runs the app, as <see cref="ServiceLookup.Run"/> describes: starts production, runs <paramref name="app"/>, and
    /// however it ends, returning or throwing, ends production on this thread while it is still current.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <param name="app">The app; returns the exit code.</param>
    /// <param name="report">Hears production's end, before and after its services are disposed.</param>
    /// <returns>The exit code <paramref name="report"/> gives once production has ended.</returns>
    /// <exception cref="InvalidOperationException">Start was already called on this lookup.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// Something could not be built; every problem is named, each with the chain that needed it.
    /// </exception>
    internal int Run(Action<Registrar> register, Func<int> app, IShutdownReport report)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(report);
        _ = Start(register);
        Layer layer = Volatile.Read(ref production)!;

        // An app that throws ends the process with its exception; its services are still disposed first.
        int exitCode = 1;
        try
        {
            exitCode = app();
        }
        finally
        {
            try
            {
                report.Disposing();
            }
            finally
            {
                _ = layer.End(disposal => exitCode = report.Disposed(exitCode, disposal));
            }
        }

        return exitCode;
    }

    /// <summary>
    /// Gets a service, fast: a shared service already answered from the current layer, by this thread or the last one to
    /// ask, with no registration of that layer's chain changed since, is handed back with no lock and nothing allocated.
    /// Everything else takes the full path.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    internal T Fast<T>()
        where T : class
    {
        if (Resolution.Building is { } scope)
        {
            return scope.Get<T>();
        }

        Layer layer = Current;
        long changes = layer.Changes;
        if (Remembered<T>(layer, changes) is { } remembered)
        {
            return remembered;
        }

        var service = (T)new Resolution(layer).Answer(typeof(T));
        if (layer.Find(typeof(T)) is { IsShared: true })
        {
            Remember(layer, changes, service);
        }

        return service;
    }

    /// <summary>
    /// Gets every item added for a type, from the current layer: production's first, then each test layer's on top. A
    /// factory that asks while it builds records the need, like <see cref="Fast{T}"/>. Fast in the same way as
    /// <see cref="Fast{T}"/>: the list already handed out for the current layer, with no registration of that layer's chain
    /// changed since, is handed back with no lock and nothing allocated, so code that reads items every frame costs nothing.
    /// </summary>
    /// <typeparam name="T">The type the items were added as.</typeparam>
    /// <returns>The items, lowest layer first.</returns>
    internal IReadOnlyList<T> AllOf<T>()
        where T : class
    {
        if (Resolution.Building is { } scope)
        {
            return scope.All<T>();
        }

        Layer layer = Current;
        long changes = layer.Changes;
        if (Remembered<Items<T>>(layer, changes) is { } remembered)
        {
            return remembered.All;
        }

        var items = new Items<T>([.. Open(layer, typeof(T)).All(typeof(T)).Cast<T>()]);
        Remember(layer, changes, items);
        return items.All;
    }

    /// <inheritdoc />
    protected override object Resolve(Type type) => new Resolution(Current).Answer(type);

    /// <inheritdoc />
    protected override IReadOnlyList<object> ResolveAll(Type type) => Open(Current, type).All(type);

    /// <summary>
    /// The layer a request for <paramref name="type"/> starts at, once it is known not to have ended.
    /// </summary>
    /// <exception cref="InvalidOperationException">The layer has ended.</exception>
    private static Layer Open(Layer layer, Type type) => layer.HasEnded ? throw Problem.Ended(type) : layer;

    /// <summary>
    /// The <typeparamref name="T"/> already answered for <paramref name="layer"/> under <paramref name="changes"/>, by this
    /// thread or the last one to ask, or null when there is none to trust.
    /// </summary>
    private static T? Remembered<T>(Layer layer, long changes)
        where T : class
    {
        if (Answered<T>.Mine is { } mine && mine.Holds(layer, changes))
        {
            return mine.Service;
        }

        if (Answered<T>.Last is { } last && last.Holds(layer, changes))
        {
            Answered<T>.Mine = last;
            return last.Service;
        }

        return null;
    }

    /// <summary>
    /// Remembers an answer for <paramref name="layer"/> under <paramref name="changes"/>, as this thread's and the last one.
    /// </summary>
    private static void Remember<T>(Layer layer, long changes, T answer)
        where T : class
    {
        var answered = new Answered<T>(layer, changes, answer);
        Answered<T>.Mine = answered;
        Answered<T>.Last = answered;
    }

    /// <summary>
    /// The startup check (DI design A.4 rule 8): every registration is built once, in registration order. A
    /// <see cref="Registrar.Shared{T}"/> is kept; an <see cref="Registrar.Each{T}"/> is disposed if it is disposable.
    /// Every problem is collected, not only the first, and thrown together. Each problem's chain starts at the
    /// registration being checked, so no two registrations report the same text.
    /// </summary>
    private static void Check(Layer layer)
    {
        var problems = new List<string>(layer.Problems);
        var causes = new List<Exception>();
        foreach (Registration registration in layer.Registrations)
        {
            try
            {
                object built = new Resolution(layer).Answer(registration.Type);
                if (!registration.IsShared)
                {
                    (built as IDisposable)?.Dispose();
                }
            }
            catch (ServiceRegistrationException failure)
            {
                problems.AddRange(failure.Problems);
                if (failure.InnerException is not null)
                {
                    causes.Add(failure.InnerException);
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new ServiceRegistrationException(problems, causes.Count == 0 ? null : new AggregateException(causes));
        }
    }

    /// <summary>
    /// Builds production: runs the registrations, locks the layer and runs the startup check.
    /// </summary>
    /// <remarks>
    /// A check that fails ends the layer before it throws, exactly as production ends at shutdown: the layer is made current
    /// for the cleanup, so a Dispose that asks for another service gets it, whatever the check had built and kept is
    /// disposed newest first, and then production is unset again, so the lookup is left as before the start. Each Dispose
    /// that throws is added to the problems.
    /// </remarks>
    private Layer Build(Action<Registrar> register)
    {
        var layer = new Layer();
        register(layer);
        layer.Lock();
        try
        {
            Check(layer);
        }
        catch (ServiceRegistrationException failure)
        {
            ServiceDisposal disposal = EndFailedStart(layer);
            if (disposal.Failures.Count == 0)
            {
                throw;
            }

            List<Exception> causes = [.. disposal.Failures.Select(undisposed => undisposed.Error)];
            if (failure.InnerException is { } cause)
            {
                causes.Insert(0, cause);
            }

            throw new ServiceRegistrationException(
                [.. failure.Problems, .. disposal.Failures.Select(undisposed => Problem.About(undisposed.Service, $"could not be disposed after the failed start: {undisposed.Error.Message}"))],
                new AggregateException(causes));
        }

        return layer;
    }

    /// <summary>
    /// Ends the layer of a start whose check failed with that layer current, as production at shutdown, then unsets it.
    /// </summary>
    private ServiceDisposal EndFailedStart(Layer layer)
    {
        Volatile.Write(ref production, layer);
        try
        {
            return layer.End();
        }
        finally
        {
            Volatile.Write(ref production, null);
        }
    }

    /// <summary>
    /// Starts production for a test process once and, when <paramref name="prepare"/> is given, the test process's own
    /// layer on top of it.
    /// </summary>
    private void StartOnce(Action<Registrar> register, Action<Layer>? prepare)
    {
        lock (test)
        {
            int was = Interlocked.CompareExchange(ref started, StartedForTests, NotStarted);
            if (was == StartedByTheApp)
            {
                throw new InvalidOperationException(
                    "ServiceLookup.Start already started production as the app: a process that runs the app cannot run tests.");
            }

            if (was != NotStarted)
            {
                return;
            }

            Layer built = Build(register);
            Volatile.Write(ref production, built);
            if (prepare is not null)
            {
                var layer = new Layer(built, fallsThrough: true);
                prepare(layer);
                Volatile.Write(ref processTests, layer);
                Volatile.Write(ref testing, true);
            }
        }
    }

    /// <summary>
    /// Makes a test layer on top of <paramref name="below"/>, after checking a test layer may begin here.
    /// </summary>
    /// <param name="below">The layer below, or null when production has not started.</param>
    /// <param name="fallsThrough">Whether a type the layer does not register is answered from below.</param>
    /// <returns>The test layer.</returns>
    private Layer NewTestLayer(Layer? below, bool fallsThrough)
    {
        if (Volatile.Read(ref started) == StartedByTheApp)
        {
            throw new InvalidOperationException("A test layer cannot begin in a process the app started.");
        }

        Layer under = below ?? (fallsThrough
            ? throw new InvalidOperationException("Production has not started for tests, so there is nothing to fall through to.")
            : new Layer());
        var layer = new Layer(under, fallsThrough);
        Volatile.Write(ref testing, true);
        return layer;
    }
}
