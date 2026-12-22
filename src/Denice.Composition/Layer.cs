// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Denice.Composition;

/// <summary>
/// One layer of registrations and the <see cref="Registrar.Shared{T}"/> services kept in it. Production is the bottom
/// layer; a test layer above it answers first and, when the test chose to, falls through to the one below for anything it
/// does not register. A lookup therefore starts at the top layer and walks down until a layer has a registration.
/// </summary>
internal sealed class Layer : Registrar
{
    private const int NotStarted = 0;
    private const int StartedByTheApp = 1;
    private const int StartedForTests = 2;

    private readonly Dictionary<Type, Registration> registrations = [];
    private readonly Dictionary<Type, List<object>> items = [];
    private readonly List<Registration> inOrder = [];
    private readonly List<string> problems = [];
    private readonly Dictionary<Type, Built> kept = [];
    private readonly List<IDisposable> owned = [];
    private long changes;
    private bool locked;
    private bool disposed;
    private bool over;
    private int started;

    /// <summary>
    /// Initializes a new instance of the <see cref="Layer"/> class: the bottom layer, production.
    /// </summary>
    internal Layer()
    {
        Gate = new Lock();
        FallsThrough = true;
        Bottom = this;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Layer"/> class on top of another.
    /// </summary>
    /// <param name="below">The layer this one sits on.</param>
    /// <param name="fallsThrough">
    /// Whether a type this layer does not register is answered from <paramref name="below"/>; when false, it fails by name.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Production below was started by the app, which runs no tests; or the layer falls through and production below has
    /// not started for tests.
    /// </exception>
    internal Layer(Layer below, bool fallsThrough)
    {
        Bottom = below.Bottom;
        int production = Volatile.Read(ref Bottom.started);
        if (production == StartedByTheApp)
        {
            throw new InvalidOperationException("A test layer cannot begin in a process the app started.");
        }

        if (fallsThrough && production == NotStarted)
        {
            throw new InvalidOperationException("Production has not started for tests, so there is nothing to fall through to.");
        }

        Below = below;
        Depth = below.Depth + 1;
        Gate = below.Gate;
        FallsThrough = fallsThrough;
    }

    /// <summary>
    /// Gets a number that changes whenever the registrations of this layer or of a layer below it change, so an answer
    /// remembered for this layer is trusted only while it is the same. Each layer counts only its own changes, and the
    /// number is their sum down the chain, so a test layer of another test changing never touches it.
    /// </summary>
    internal long Changes
    {
        get
        {
            long sum = 0;
            for (Layer? layer = this; layer is not null; layer = layer.Below)
            {
                sum += Volatile.Read(ref layer.changes);
            }

            return sum;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the layer has ended: its services are disposed and forgotten, and it hands out and
    /// builds nothing more.
    /// </summary>
    internal bool HasEnded => Volatile.Read(ref over);

    /// <summary>
    /// Gets the layer this one sits on, or null for production.
    /// </summary>
    internal Layer? Below { get; }

    /// <summary>
    /// Gets how many layers lie below this one (production is 0).
    /// </summary>
    internal int Depth { get; }

    /// <summary>
    /// Gets a value indicating whether a type this layer does not register is answered from the layer below.
    /// </summary>
    internal bool FallsThrough { get; }

    /// <summary>
    /// Gets the one lock every layer of a stack shares. It guards registering, finding, and building and keeping a
    /// <see cref="Registrar.Shared{T}"/>, so two threads asking for one at the same time get the same instance, built
    /// once. It is re-entrant, so a factory may ask for other services while it is held.
    /// </summary>
    internal Lock Gate { get; }

    /// <summary>
    /// Gets the problems found while registering (a type registered twice, or one of the lookup's own types).
    /// </summary>
    internal IReadOnlyList<string> Problems => problems;

    /// <summary>
    /// Gets the bottom layer of this one's chain: production.
    /// </summary>
    private Layer Bottom { get; }

    /// <summary>
    /// Makes an isolated layer for the locator's own tests, as Landorphan's
    /// <c>IocContainer.TestHookCreateIsolatedContainer</c> makes an isolated container: the bottom layer, in no locator,
    /// so a test drives the container behaviours (registration, starting once as the app or for tests, the startup check,
    /// Shared and Each, locking) on it without a second locator. DN0120 lets only the locator's own test folder call it.
    /// </summary>
    /// <returns>A new bottom layer.</returns>
    internal static Layer TestHookCreateIsolatedLayer() => new();

    /// <summary>
    /// Makes an isolated layer for the locator's own tests on top of another isolated layer, as Landorphan's tests make
    /// a child container. DN0120 lets only the locator's own test folder call it.
    /// </summary>
    /// <param name="below">The layer the new one sits on.</param>
    /// <param name="fallsThrough">Whether a type the new layer does not register is answered from below.</param>
    /// <returns>The new layer.</returns>
    internal static Layer TestHookCreateIsolatedLayer(Layer below, bool fallsThrough) => new(below, fallsThrough);

    /// <summary>
    /// Starts this bottom layer as the app's production, once (<c>ServiceLookup.Start</c> hands its registrations here):
    /// see <see cref="Build"/>. Production answers nothing before it starts.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <exception cref="InvalidOperationException">Production was already started, as the app or for tests.</exception>
    /// <exception cref="ServiceRegistrationException">Something could not be built; every problem is named.</exception>
    internal void Start(Action<Registrar> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        if (Interlocked.CompareExchange(ref started, StartedByTheApp, NotStarted) != NotStarted)
        {
            throw new InvalidOperationException(
                "ServiceLookup.Start was already called: production starts once, at the composition point.");
        }

        Build(register);
    }

    /// <summary>
    /// Runs the app on this bottom layer as production (<c>ServiceLookup.Run</c> hands it here): starts it as
    /// <see cref="Start"/> does, runs <paramref name="app"/>, and however it ends, returning or throwing, ends it on this
    /// thread (the app's main thread) while it still answers: every service it built and kept is disposed, newest first,
    /// each once, so a service's Dispose gets the same services it was built with. A Dispose that throws does not stop the
    /// others. <paramref name="report"/> hears just before the disposal and, with what was disposed and each Dispose that
    /// threw, once it is over; both while the layer still answers.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <param name="app">The app; returns the exit code.</param>
    /// <param name="report">Hears production's end, before and after its services are disposed.</param>
    /// <returns>The exit code <paramref name="report"/> gives once production has ended.</returns>
    /// <exception cref="InvalidOperationException">Production was already started, as the app or for tests.</exception>
    /// <exception cref="ServiceRegistrationException">Something could not be built; every problem is named.</exception>
    internal int Run(Action<Registrar> register, Func<int> app, IShutdownReport report)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(report);
        Start(register);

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
                _ = End(disposal => exitCode = report.Disposed(exitCode, disposal));
            }
        }

        return exitCode;
    }

    /// <summary>
    /// Starts this bottom layer as production for a test process, once: the same registrations and startup check the app
    /// runs (<see cref="Build"/>), so a test that falls through gets exactly what the app would. Later calls do nothing.
    /// </summary>
    /// <param name="register">Registers every production service (the top assembly's <c>Register</c> method).</param>
    /// <returns>Whether this call started it.</returns>
    /// <exception cref="InvalidOperationException">The app already started production: a process that runs the app runs no tests.</exception>
    /// <exception cref="ServiceRegistrationException">Something could not be built; every problem is named.</exception>
    internal bool StartForTests(Action<Registrar> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        int was = Interlocked.CompareExchange(ref started, StartedForTests, NotStarted);
        if (was == StartedByTheApp)
        {
            throw new InvalidOperationException(
                "ServiceLookup.Start already started production as the app: a process that runs the app cannot run tests.");
        }

        if (was != NotStarted)
        {
            return false;
        }

        Build(register);
        return true;
    }

    /// <summary>
    /// Locks the layer: any later registration throws.
    /// </summary>
    internal void Lock()
    {
        lock (Gate)
        {
            locked = true;
        }
    }

    /// <summary>
    /// Registers a service that is made once from the one the layer below answers: a test's fake on top of the real
    /// service.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="wrap">Builds the wrapper around the service the layer below answers.</param>
    internal void Wrap<T>(Func<T, T> wrap)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(wrap);
        Layer below = Below ?? throw new InvalidOperationException(
            Problem.About(typeof(T), "cannot be wrapped: there is no layer below this one to answer the real service"));
        Add(typeof(T), _ => wrap((T)new Resolution(below).Answer(typeof(T))), isShared: true, isOwned: true);
    }

    /// <summary>
    /// Gets the service the layer below answers: the real one a test's fake sits on.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service the layer below answers.</returns>
    internal T FromBelow<T>()
        where T : class =>
        (T)new Resolution(Below ?? throw new InvalidOperationException(
            Problem.About(typeof(T), "cannot be read from below: there is no layer below this one"))).Answer(typeof(T));

    /// <summary>
    /// Registers a service the caller made and keeps owning: it is handed out as it is and never disposed by the layer.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="service">The service.</param>
    internal void Use<T>(T service)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(service);
        Add(typeof(T), _ => service, isShared: true, isOwned: false);
    }

    /// <summary>
    /// Finds the registration that answers a service type from this layer: this layer's own, or the nearest below for as
    /// long as each layer passed falls through.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <returns>The registration, or null when no layer reached from here registers the type.</returns>
    internal Registration? Find(Type type)
    {
        lock (Gate)
        {
            for (Layer? layer = this; layer is not null; layer = layer.FallsThrough ? layer.Below : null)
            {
                layer.ThrowIfProductionNotStarted();
                if (layer.registrations.TryGetValue(type, out Registration? registration))
                {
                    return registration;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Gets every item added for a type that a request starting at this layer reaches: the items of each layer from the
    /// lowest reached up to this one, each layer's in the order they were added, the same object only once.
    /// </summary>
    /// <param name="type">The type the items were added as.</param>
    /// <returns>The items, lowest layer first.</returns>
    /// <exception cref="InvalidOperationException">This layer has ended: an ended layer hands out nothing.</exception>
    internal IReadOnlyList<object> All(Type type)
    {
        if (HasEnded)
        {
            throw Problem.Ended(type);
        }

        lock (Gate)
        {
            var reached = new List<Layer>();
            for (Layer? layer = this; layer is not null; layer = layer.FallsThrough ? layer.Below : null)
            {
                layer.ThrowIfProductionNotStarted();
                reached.Add(layer);
            }

            var all = new List<object>();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            for (int index = reached.Count - 1; index >= 0; index--)
            {
                if (reached[index].items.TryGetValue(type, out List<object>? added))
                {
                    all.AddRange(added.Where(seen.Add));
                }
            }

            return all;
        }
    }

    /// <summary>
    /// Finds the highest layer a request starting at this layer reaches that answers a type: one that registers it or
    /// holds items of it. A service built from what it answers is kept no lower than that layer.
    /// </summary>
    /// <param name="type">The service type, or the type of the items.</param>
    /// <returns>The layer, or null when no layer reached from here answers the type.</returns>
    internal Layer? Answering(Type type)
    {
        lock (Gate)
        {
            for (Layer? layer = this; layer is not null; layer = layer.FallsThrough ? layer.Below : null)
            {
                layer.ThrowIfProductionNotStarted();
                if (layer.registrations.ContainsKey(type) || layer.items.ContainsKey(type))
                {
                    return layer;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Gets a value indicating whether a request starting at this layer stops before production: a layer on the way
    /// down fails what it does not register.
    /// </summary>
    /// <returns>True when some layer from here down does not fall through.</returns>
    internal bool StopsBeforeProduction()
    {
        for (Layer layer = this; layer.Below is not null; layer = layer.Below)
        {
            if (!layer.FallsThrough)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a <see cref="Registrar.Shared{T}"/> kept in this layer. Call it holding <see cref="Gate"/>.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <returns>The kept service, or null when this layer keeps none of that type.</returns>
    internal Built? Kept(Type type) => kept.GetValueOrDefault(type);

    /// <summary>
    /// Keeps a <see cref="Registrar.Shared{T}"/> in this layer. Call it holding <see cref="Gate"/>. A layer that has begun
    /// to end takes on nothing new to dispose: a service it would have to dispose that is first built then is disposed at
    /// once and the build fails naming its type, so nothing is left undisposed. A service it does not dispose (handed in,
    /// or not disposable) is still kept until the layer forgets what it kept.
    /// </summary>
    /// <param name="registration">The registration it was built from.</param>
    /// <param name="built">The service and what it needed.</param>
    /// <exception cref="InvalidOperationException">The layer has begun to end and would have to dispose the service.</exception>
    internal void Keep(Registration registration, Built built)
    {
        IDisposable? toDispose = registration.IsOwned ? built.Instance as IDisposable : null;
        if (disposed && toDispose is not null)
        {
            toDispose.Dispose();
            throw new InvalidOperationException(Problem.About(registration.Type, "first built while its layer is ending; a layer takes on nothing new to dispose once its disposal has begun"));
        }

        kept.Add(registration.Type, built);
        if (toDispose is not null)
        {
            owned.Add(toDispose);
        }
    }

    /// <summary>
    /// Ends the layer: it takes no more registrations and keeps no new service (<see cref="Keep"/>), and every disposable
    /// service it built and kept is disposed, newest first, while the layer still answers what it kept, so a service's
    /// Dispose gets the same services it was built with. A service kept under several registrations is disposed once. A
    /// service a hold the layer reaches keeps (<see cref="IShutdownHold"/>) is not disposed, and is listed with why. A
    /// Dispose that throws does not stop the others: it is listed in what this returns. Once every service is disposed,
    /// <paramref name="ended"/> hears what was, while the layer still answers what it kept; only then does the layer forget
    /// it and end, handing out and building nothing more (<see cref="HasEnded"/>). Ending it twice does nothing.
    /// </summary>
    /// <param name="ended">Hears what was disposed, while the layer still answers what it kept; null for no one.</param>
    /// <returns>What was disposed, and each Dispose that threw.</returns>
    internal ServiceDisposal End(Action<ServiceDisposal>? ended = null)
    {
        IDisposable[] toDispose;
        lock (Gate)
        {
            if (disposed)
            {
                return new ServiceDisposal(0, [], []);
            }

            disposed = true;
            locked = true;
            toDispose = [.. owned];
            owned.Clear();
        }

        try
        {
            ServiceDisposal disposal = DisposeEach(toDispose, [.. All(typeof(IShutdownHold)).Cast<IShutdownHold>()]);
            ended?.Invoke(disposal);
            return disposal;
        }
        finally
        {
            lock (Gate)
            {
                kept.Clear();
                Volatile.Write(ref over, true);
                _ = Interlocked.Increment(ref changes);
            }
        }
    }

    /// <inheritdoc />
    protected override void Add(Type type, Func<Resolver, object> make, bool isShared) =>
        Add(type, make, isShared, isOwned: true);

    /// <inheritdoc />
    protected override void AddItem(Type type, object item)
    {
        lock (Gate)
        {
            ThrowIfLocked(type);
            if (!items.TryGetValue(type, out List<object>? added))
            {
                added = [];
                items.Add(type, added);
            }

            added.Add(item);
            _ = Interlocked.Increment(ref changes);
        }
    }

    /// <summary>
    /// Disposes the services the layer built and kept, newest first, each once, but for those a hold keeps; a Dispose that
    /// throws is listed, and the rest go on.
    /// </summary>
    private static ServiceDisposal DisposeEach(IDisposable[] toDispose, IShutdownHold[] holds)
    {
        var seen = new HashSet<IDisposable>(ReferenceEqualityComparer.Instance);
        var keptUndisposed = new List<KeptService>();
        var failures = new List<DisposeFailure>();
        int disposedCount = 0;
        for (int index = toDispose.Length - 1; index >= 0; index--)
        {
            IDisposable service = toDispose[index];
            if (!seen.Add(service))
            {
                continue;
            }

            if (holds.Select(hold => hold.Keeps(service)).FirstOrDefault(reason => reason is not null) is { } reason)
            {
                keptUndisposed.Add(new KeptService(service.GetType(), reason));
                continue;
            }

            disposedCount++;
            try
            {
                service.Dispose();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failures.Add(new DisposeFailure(service.GetType(), error));
            }
        }

        return new ServiceDisposal(disposedCount, keptUndisposed, failures);
    }

    private void ThrowIfLocked(Type type)
    {
        if (locked)
        {
            string why = disposed
                ? "registered in a test layer that has ended"
                : "registered after ServiceLookup.Start returned; production is locked, so register it in a Register method";
            throw new InvalidOperationException(Problem.About(type, why));
        }
    }

    private void Add(Type type, Func<Resolver, object> make, bool isShared, bool isOwned)
    {
        lock (Gate)
        {
            ThrowIfLocked(type);

            if (type == typeof(Resolver) || type == typeof(Registrar))
            {
                problems.Add(Problem.About(type, "the lookup's own types cannot be registered"));
                return;
            }

            var registration = new Registration(type, make, isShared, isOwned, this);
            if (!registrations.TryAdd(type, registration))
            {
                problems.Add(Problem.About(type, "registered twice in one layer"));
                return;
            }

            inOrder.Add(registration);
            _ = Interlocked.Increment(ref changes);
        }
    }

    /// <summary>
    /// Builds production: runs <paramref name="register"/> on this layer, locks it, and runs the startup check (DI design
    /// A.4 rule 8), which builds every registration once, in registration order. A <see cref="Registrar.Shared{T}"/> is
    /// kept; an <see cref="Registrar.Each{T}"/> is disposed if it is disposable. Every problem is collected, not only the
    /// first, and thrown together. Each problem's chain starts at the registration being checked, so no two registrations
    /// report the same text.
    /// </summary>
    /// <remarks>
    /// A check that fails ends the layer before it throws, exactly as production ends at shutdown (<see cref="End"/>): the
    /// layer still answers during the cleanup, so a Dispose that asks for another service gets it, whatever the check had
    /// built and kept is disposed newest first, and then the layer answers nothing. Each Dispose that throws is added to
    /// the problems.
    /// </remarks>
    private void Build(Action<Registrar> register)
    {
        register(this);
        Lock();
        var found = new List<string>(problems);
        var causes = new List<Exception>();
        foreach (Registration registration in inOrder)
        {
            try
            {
                object built = new Resolution(this).Answer(registration.Type);
                if (!registration.IsShared)
                {
                    (built as IDisposable)?.Dispose();
                }
            }
            catch (ServiceRegistrationException failure)
            {
                found.AddRange(failure.Problems);
                if (failure.InnerException is not null)
                {
                    causes.Add(failure.InnerException);
                }
            }
        }

        if (found.Count == 0)
        {
            return;
        }

        Exception? cause = causes.Count == 0 ? null : new AggregateException(causes);
        ServiceDisposal disposal = End();
        if (disposal.Failures.Count == 0)
        {
            throw new ServiceRegistrationException(found, cause);
        }

        List<Exception> errors = [.. disposal.Failures.Select(undisposed => undisposed.Error)];
        if (cause is not null)
        {
            errors.Insert(0, cause);
        }

        throw new ServiceRegistrationException(
            [.. found, .. disposal.Failures.Select(undisposed => Problem.About(undisposed.Service, $"could not be disposed after the failed start: {undisposed.Error.Message}"))],
            new AggregateException(errors));
    }

    /// <summary>
    /// Refuses to answer from production before it has started: a request that reaches this layer as the bottom of its
    /// chain needs production's registrations, and production has none until <see cref="Start"/> or
    /// <see cref="StartForTests"/>.
    /// </summary>
    private void ThrowIfProductionNotStarted()
    {
        if (Below is null && Volatile.Read(ref started) == NotStarted)
        {
            throw new InvalidOperationException(
                "ServiceLookup.Start has not completed: call it once at the composition point before getting a service.");
        }
    }
}
