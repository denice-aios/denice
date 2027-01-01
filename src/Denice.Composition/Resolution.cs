// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// One request for a service and everything built to answer it. It starts at one layer and every factory it runs asks
/// from that same layer, so a service registered in production but built for a higher layer gets that layer's services
/// (DI design A.4 rule 2). It tracks the chain being built, to name cycles and who needed a missing service, and what
/// each service needed, to decide where a <see cref="Registrar.Shared{T}"/> is kept (A.4 rule 3).
/// </summary>
internal sealed class Resolution
{
    [ThreadStatic]
    private static Scope? building;

    private readonly Layer start;
    private readonly List<Type> chain = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="Resolution"/> class.
    /// </summary>
    /// <param name="start">The layer the request starts at.</param>
    internal Resolution(Layer start) => this.start = start;

    /// <summary>
    /// Gets the resolver of the factory running on this thread, or null when none is: a constructor that calls
    /// <see cref="ServiceLookup.Get{T}"/> while its factory runs asks through it, so what it needed is recorded.
    /// </summary>
    internal static Scope? Building => building;

    /// <summary>
    /// Answers the request.
    /// </summary>
    /// <param name="type">The service type asked for.</param>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException">The layer the request starts at has ended.</exception>
    internal object Answer(Type type) => start.HasEnded ? throw Problem.Ended(type) : Resolve(type, []);

    /// <summary>
    /// Resolves one service for whoever is being built, and records what it needed into <paramref name="needs"/>.
    /// </summary>
    /// <param name="type">The service type asked for.</param>
    /// <param name="needs">What the asker needs so far; this service and everything it needed are added.</param>
    /// <returns>The service.</returns>
    internal object Resolve(Type type, HashSet<Type> needs)
    {
        if (chain.Contains(type))
        {
            throw Problem.Cycle(type, chain);
        }

        Registration registration = start.Find(type)
            ?? throw (start.StopsBeforeProduction() ? Problem.NotFaked(type, chain) : Problem.NotRegistered(type, chain));
        Built built = registration.IsShared ? Shared(registration) : Build(registration);
        needs.Add(type);
        needs.UnionWith(built.Needs);
        return built.Instance;
    }

    /// <summary>
    /// Gets every item added for a type for whoever is being built, and records the type into
    /// <paramref name="needs"/>, so what is built from the items is kept no lower than the highest layer that added one.
    /// </summary>
    /// <param name="type">The type the items were added as.</param>
    /// <param name="needs">What the asker needs so far; the type is added.</param>
    /// <returns>The items, lowest layer first.</returns>
    internal IReadOnlyList<object> ResolveAll(Type type, HashSet<Type> needs)
    {
        needs.Add(type);
        return start.All(type);
    }

    /// <summary>
    /// Makes <paramref name="scope"/> the resolver of the factory running on this thread.
    /// </summary>
    /// <returns>The one it replaces, to put back when the factory returns.</returns>
    private static Scope? Enter(Scope? scope)
    {
        Scope? outer = building;
        building = scope;
        return outer;
    }

    private Built Shared(Registration registration)
    {
        lock (start.Gate)
        {
            for (Layer? layer = start; layer != registration.Owner.Below; layer = layer.Below)
            {
                Built? kept = layer!.Kept(registration.Type);
                if (kept is not null && StillAnswers(layer, kept.Needs))
                {
                    return kept;
                }
            }

            Built built = Build(registration);
            Home(registration.Owner, built.Needs).Keep(registration, built);
            return built;
        }
    }

    /// <summary>
    /// A service kept in <paramref name="layer"/> may be handed out from the start layer only when every service it needed
    /// is still answered from the same layer, i.e. no layer between them overrides one of its needs.
    /// </summary>
    private bool StillAnswers(Layer layer, IReadOnlySet<Type> needs)
    {
        foreach (Type need in needs)
        {
            if (start.Answering(need)?.Depth > layer.Depth)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The layer a new <see cref="Registrar.Shared{T}"/> is kept in: the highest of its own registration's layer and every
    /// layer that answered one of its needs. Nothing built on a higher layer's service is kept below it.
    /// </summary>
    private Layer Home(Layer owner, IReadOnlySet<Type> needs)
    {
        Layer home = owner;
        foreach (Type need in needs)
        {
            if (start.Answering(need) is { } answered && answered.Depth > home.Depth)
            {
                home = answered;
            }
        }

        return home;
    }

    private Built Build(Registration registration)
    {
        chain.Add(registration.Type);
        var scope = new Scope(this);
        Scope? outer = Enter(scope);
        try
        {
            object? made = Make(registration, scope);
            return new Built(made ?? throw Problem.ReturnedNull(registration.Type, Consumers()), scope.Needs);
        }
        finally
        {
            Enter(outer);
            scope.Close();
            chain.RemoveAt(chain.Count - 1);
        }
    }

    private object? Make(Registration registration, Scope scope)
    {
        try
        {
            return registration.Make(scope);
        }
        catch (Exception cause) when (cause is not ServiceRegistrationException)
        {
            throw Problem.Failed(registration.Type, Consumers(), cause);
        }
    }

    /// <summary>
    /// The services that needed the one being built (the chain without its last entry).
    /// </summary>
    private List<Type> Consumers() => chain[..^1];
}
