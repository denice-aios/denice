// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;

namespace Denice.Composition;

/// <summary>
/// The lookup behind <see cref="ServiceLookup"/>: production's layer, started once, and the startup check. It is an instance
/// so each unit test can start its own; the process has exactly one, held by <see cref="ServiceLookup"/>.
/// </summary>
internal sealed class Lookup : Resolver
{
    private int started;
    private Layer? production;

    /// <summary>
    /// Gets the layer a request starts at. Production is the only layer until test layers are added on top of it.
    /// </summary>
    private Layer Current => Volatile.Read(ref production) ?? throw new InvalidOperationException(
        "ServiceLookup.Start has not completed: call it once at the composition point before getting a service.");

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
        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            throw new InvalidOperationException(
                "ServiceLookup.Start was already called: production starts once, at the composition point.");
        }

        var layer = new Layer();
        register(layer);
        layer.Lock();
        Check(layer);
        Volatile.Write(ref production, layer);
        return this;
    }

    /// <inheritdoc />
    protected override object Resolve(Type type) => new Resolution(Current).Answer(type);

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
