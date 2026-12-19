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

    /// <summary>
    /// Initializes a new instance of the <see cref="Layer"/> class: the bottom layer, production.
    /// </summary>
    internal Layer()
    {
        Gate = new Lock();
        FallsThrough = true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Layer"/> class on top of another.
    /// </summary>
    /// <param name="below">The layer this one sits on.</param>
    /// <param name="fallsThrough">
    /// Whether a type this layer does not register is answered from <paramref name="below"/>; when false, it fails by name.
    /// </param>
    internal Layer(Layer below, bool fallsThrough)
    {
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
    /// Gets this layer's registrations in the order they were made.
    /// </summary>
    internal IReadOnlyList<Registration> Registrations => inOrder;

    /// <summary>
    /// Gets the problems found while registering (a type registered twice, or one of the lookup's own types).
    /// </summary>
    internal IReadOnlyList<string> Problems => problems;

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
    internal IReadOnlyList<object> All(Type type)
    {
        lock (Gate)
        {
            var reached = new List<Layer>();
            for (Layer? layer = this; layer is not null; layer = layer.FallsThrough ? layer.Below : null)
            {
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
}
