// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;

namespace Denice.Composition;

/// <summary>
/// One layer of registrations and the <see cref="Registrar.Shared{T}"/> services kept in it. Production is the bottom
/// layer; a layer above it answers first and falls through to the one below for anything it does not register. A lookup
/// therefore starts at the top layer and walks down until a layer has a registration.
/// </summary>
internal sealed class Layer : Registrar
{
    private readonly Dictionary<Type, Registration> registrations = [];
    private readonly List<Registration> inOrder = [];
    private readonly List<string> problems = [];
    private readonly Dictionary<Type, Built> kept = [];
    private bool locked;

    /// <summary>
    /// Initializes a new instance of the <see cref="Layer"/> class: the bottom layer, production.
    /// </summary>
    internal Layer()
    {
        Gate = new Lock();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Layer"/> class on top of another.
    /// </summary>
    /// <param name="below">The layer this one falls through to.</param>
    internal Layer(Layer below)
    {
        Below = below;
        Depth = below.Depth + 1;
        Gate = below.Gate;
    }

    /// <summary>
    /// Gets the layer this one falls through to, or null for production.
    /// </summary>
    internal Layer? Below { get; }

    /// <summary>
    /// Gets how many layers lie below this one (production is 0).
    /// </summary>
    internal int Depth { get; }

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
    /// Finds the registration that answers a service type from this layer: this layer's own, or the nearest below.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <returns>The registration, or null when no layer from here down registers the type.</returns>
    internal Registration? Find(Type type)
    {
        lock (Gate)
        {
            for (Layer? layer = this; layer is not null; layer = layer.Below)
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
    /// Gets a <see cref="Registrar.Shared{T}"/> kept in this layer. Call it holding <see cref="Gate"/>.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <returns>The kept service, or null when this layer keeps none of that type.</returns>
    internal Built? Kept(Type type) => kept.GetValueOrDefault(type);

    /// <summary>
    /// Keeps a <see cref="Registrar.Shared{T}"/> in this layer. Call it holding <see cref="Gate"/>.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <param name="built">The service and what it needed.</param>
    internal void Keep(Type type, Built built) => kept.Add(type, built);

    /// <inheritdoc />
    protected override void Add(Type type, Func<Resolver, object> make, bool isShared)
    {
        lock (Gate)
        {
            if (locked)
            {
                throw new InvalidOperationException(
                    Problem.About(type, "registered after ServiceLookup.Start returned; production is locked, so register it in a Register method"));
            }

            if (type == typeof(Resolver) || type == typeof(Registrar))
            {
                problems.Add(Problem.About(type, "the lookup's own types cannot be registered"));
                return;
            }

            var registration = new Registration(type, make, isShared, this);
            if (!registrations.TryAdd(type, registration))
            {
                problems.Add(Problem.About(type, "registered twice in one layer"));
                return;
            }

            inOrder.Add(registration);
        }
    }
}
