// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Denice.Composition;

/// <summary>
/// The service locator behind <see cref="ServiceLookup"/>: production's layer, started once, the startup check, and the
/// test layers a test puts on top of production. Like Landorphan's <c>IocServiceLocator</c>, every member a caller can use
/// is an explicit implementation of one of its interfaces (<see cref="IServiceLookup"/>, <see cref="IServiceLookupManager"/>,
/// <see cref="ITestLayers"/>), so it is reached only through them and never as its own type; only
/// <see cref="ServiceLookup"/> makes one (DN0120). The process has exactly one, held by <see cref="ServiceLookup"/>; the
/// locator's own unit tests get fresh ones through <see cref="ServiceLookup.NewForTests"/>.
/// </summary>
internal sealed class Lookup : ILocator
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

    /// <inheritdoc />
    IServiceLookup IServiceLookupManager.Start(Action<Registrar> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        if (Interlocked.CompareExchange(ref started, StartedByTheApp, NotStarted) != NotStarted)
        {
            throw new InvalidOperationException(
                "ServiceLookup.Start was already called: production starts once, at the composition point.");
        }

        Volatile.Write(ref production, Build(registrations));
        return this;
    }

    /// <inheritdoc />
    void ITestLayers.StartForTests(Action<Registrar> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        StartOnce(register, prepare: null);
    }

    /// <inheritdoc />
    void ITestLayers.StartForTests(Action<Registrar> register, Action<Layer> prepare)
    {
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(prepare);
        StartOnce(register, prepare);
    }

    /// <inheritdoc />
    T ITestLayers.Production<T>() =>
        (T)new Resolution(Volatile.Read(ref production) ?? throw new InvalidOperationException(
            "Production has not started, so there is no real service to read.")).Answer(typeof(T));

    /// <inheritdoc />
    Layer ITestLayers.Begin(bool fallsThrough)
    {
        Layer layer = NewTestLayer(TestOrProduction, fallsThrough);
        test.Value = layer;
        return layer;
    }

    /// <inheritdoc />
    Layer ITestLayers.BeginReal()
    {
        Layer layer = NewTestLayer(Volatile.Read(ref production), fallsThrough: true);
        test.Value = layer;
        return layer;
    }

    /// <inheritdoc />
    Layer ITestLayers.BeginForProcess(bool fallsThrough)
    {
        Layer layer = NewTestLayer(Volatile.Read(ref production), fallsThrough);
        return Interlocked.CompareExchange(ref wholeProcess, layer, null) is null
            ? layer
            : throw new InvalidOperationException("A test layer for the whole process is already current; end it first.");
    }

    /// <inheritdoc />
    void ITestLayers.End(Layer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (ReferenceEquals(test.Value, layer))
        {
            // A test layer below this one (a test that began inside another) becomes current again; production and the
            // test process's own layer are never held as a flow's test layer.
            test.Value = layer.Below is { Depth: > 0 } below && !ReferenceEquals(below, Volatile.Read(ref processTests)) ? below : null;
        }

        _ = Interlocked.CompareExchange(ref wholeProcess, null, layer);
        layer.End();
    }

    /// <summary>
    /// Gets a service, fast: a shared service already answered from the current layer, by this thread or the last one to
    /// ask, with no registration of that layer's chain changed since, is handed back with no lock and nothing allocated.
    /// Everything else takes the full path.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    T IServiceLookup.Resolve<T>()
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
    /// factory that asks while it builds records the need, like <see cref="IServiceLookup.Resolve{T}"/>, and it is fast in the
    /// same way: the list already handed out for the current layer, with no registration of that layer's chain changed
    /// since, is handed back with no lock and nothing allocated, so code that reads items every frame costs nothing.
    /// </summary>
    /// <typeparam name="T">The type the items were added as.</typeparam>
    /// <returns>The items, lowest layer first.</returns>
    IReadOnlyList<T> IServiceLookup.ResolveAll<T>()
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

        var items = new Items<T>([.. layer.All(typeof(T)).Cast<T>()]);
        Remember(layer, changes, items);
        return items.All;
    }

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
    /// Builds production: runs the registrations, locks the layer and runs the startup check.
    /// </summary>
    private static Layer Build(Action<Registrar> register)
    {
        var layer = new Layer();
        register(layer);
        layer.Lock();
        Check(layer);
        return layer;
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
