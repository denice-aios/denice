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
/// <see cref="ServiceLookup"/> makes one, once (DN0120): the process has exactly one, held by <see cref="ServiceLookup"/>.
/// The registration, resolution and startup check it runs live in <see cref="Layer"/>, which the locator's own tests
/// drive on isolated layers (<see cref="Layer.TestHookCreateIsolatedLayer()"/>), as Landorphan's tests drive an isolated
/// container.
/// </summary>
internal sealed class Lookup : ILocator
{
    private readonly AsyncLocal<Layer?> test = new();
    private readonly Layer production = new();
    private Layer? processTests;
    private Layer? wholeProcess;
    private bool testing;

    /// <summary>
    /// Gets the layer a request starts at: the test layer this flow of work is in, else the test layer for the whole
    /// process (which threads the operating system starts see), else the test process's own layer, else production.
    /// Production answers only once it has started (<see cref="Layer.Start"/>).
    /// </summary>
    private Layer Current => Volatile.Read(ref testing) ? TestOrProduction : production;

    /// <summary>
    /// Gets the test layer this flow of work is in, else the one for the whole process, else the test process's own layer,
    /// else production.
    /// </summary>
    private Layer TestOrProduction => test.Value ?? Volatile.Read(ref wholeProcess) ?? Volatile.Read(ref processTests) ?? production;

    /// <inheritdoc />
    IServiceLookup IServiceLookupManager.Start(Action<Registrar> registrations)
    {
        production.Start(registrations);
        return this;
    }

    /// <inheritdoc />
    int IServiceLookupManager.Run(Action<Registrar> registrations, Func<int> app, IShutdownReport report) =>
        production.Run(registrations, app, report);

    /// <inheritdoc />
    void ITestLayers.StartForTests(Action<Registrar> register) => StartOnce(register, prepare: null);

    /// <inheritdoc />
    void ITestLayers.StartForTests(Action<Registrar> register, Action<Layer> prepare)
    {
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(prepare);
        StartOnce(register, prepare);
    }

    /// <inheritdoc />
    T ITestLayers.Production<T>() => (T)new Resolution(production).Answer(typeof(T));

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
        Layer layer = NewTestLayer(production, fallsThrough: true);
        test.Value = layer;
        return layer;
    }

    /// <inheritdoc />
    Layer ITestLayers.BeginForProcess(bool fallsThrough)
    {
        Layer layer = NewTestLayer(production, fallsThrough);
        return Interlocked.CompareExchange(ref wholeProcess, layer, null) is null
            ? layer
            : throw new InvalidOperationException("A test layer for the whole process is already current; end it first.");
    }

    /// <inheritdoc />
    void ITestLayers.End(Layer layer)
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
    /// Starts production for a test process once (<see cref="Layer.StartForTests"/>) and, the first time, when
    /// <paramref name="prepare"/> is given, the test process's own layer on top of it. Callers wait for the one that
    /// starts it.
    /// </summary>
    private void StartOnce(Action<Registrar> register, Action<Layer>? prepare)
    {
        lock (test)
        {
            if (!production.StartForTests(register) || prepare is null)
            {
                return;
            }

            var layer = new Layer(production, fallsThrough: true);
            prepare(layer);
            Volatile.Write(ref processTests, layer);
            Volatile.Write(ref testing, true);
        }
    }

    /// <summary>
    /// Makes a test layer on top of <paramref name="below"/>; the layer itself refuses to begin where a test layer may
    /// not (<see cref="Layer(Layer, bool)"/>).
    /// </summary>
    /// <param name="below">The layer below.</param>
    /// <param name="fallsThrough">Whether a type the layer does not register is answered from below.</param>
    /// <returns>The test layer.</returns>
    private Layer NewTestLayer(Layer below, bool fallsThrough)
    {
        var layer = new Layer(below, fallsThrough);
        Volatile.Write(ref testing, true);
        return layer;
    }
}
