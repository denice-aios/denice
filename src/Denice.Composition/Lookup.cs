// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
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
    private bool testing;

    /// <summary>
    /// Gets the layer a request starts at: the test layer this flow of work is in, or production.
    /// </summary>
    private Layer Current
    {
        get
        {
            Layer? layer = Volatile.Read(ref testing) ? test.Value ?? Volatile.Read(ref production) : Volatile.Read(ref production);
            return layer ?? throw new InvalidOperationException(
                "ServiceLookup.Start has not completed: call it once at the composition point before getting a service.");
        }
    }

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
        lock (test)
        {
            int was = Interlocked.CompareExchange(ref started, StartedForTests, NotStarted);
            if (was == StartedByTheApp)
            {
                throw new InvalidOperationException(
                    "ServiceLookup.Start already started production as the app: a process that runs the app cannot run tests.");
            }

            if (was == NotStarted)
            {
                Volatile.Write(ref production, Build(register));
            }
        }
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
        if (Volatile.Read(ref started) == StartedByTheApp)
        {
            throw new InvalidOperationException("A test layer cannot begin in a process the app started.");
        }

        Layer below = test.Value ?? Volatile.Read(ref production) ?? (fallsThrough
            ? throw new InvalidOperationException("Production has not started for tests, so there is nothing to fall through to.")
            : new Layer());
        var layer = new Layer(below, fallsThrough);
        Volatile.Write(ref testing, true);
        test.Value = layer;
        return layer;
    }

    /// <summary>
    /// Ends a test's layer: the flow of work returns to the layer below it, and everything the test layer built and kept
    /// is disposed.
    /// </summary>
    /// <param name="layer">The layer <see cref="Begin"/> returned.</param>
    internal void End(Layer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (ReferenceEquals(test.Value, layer))
        {
            // A test layer below this one (a test that began inside another) becomes current again; production is never
            // held as a test layer.
            test.Value = layer.Below is { Depth: > 0 } below ? below : null;
        }

        layer.End();
    }

    /// <summary>
    /// Gets a service, fast: a shared service already answered from the current layer, with no registration changed since,
    /// is handed back with no lock and nothing allocated. Everything else takes the full path.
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
        Answered<T>? answered = Answered<T>.Last;
        if (answered is not null && ReferenceEquals(answered.Layer, layer) && answered.Changes == Layer.Changes)
        {
            return answered.Service;
        }

        long changes = Layer.Changes;
        var service = (T)new Resolution(layer).Answer(typeof(T));
        if (layer.Find(typeof(T)) is { IsShared: true })
        {
            Answered<T>.Last = new Answered<T>(layer, changes, service);
        }

        return service;
    }

    /// <inheritdoc />
    protected override object Resolve(Type type) => new Resolution(Current).Answer(type);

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
}
