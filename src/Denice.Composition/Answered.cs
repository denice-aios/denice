// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// The last shared <typeparamref name="T"/> this thread was handed, the layer it was answered from, and the registration
/// count it was answered under. <see cref="Lookup.Fast{T}"/> hands it back again with no lock and nothing allocated while
/// the request starts at the same layer and no registration of that layer's chain has changed since; otherwise it takes the
/// full path and replaces it. One per thread, so tests running side by side on their own layers never evict each other's
/// answer (an allocation-free path stays allocation-free under a parallel test run); one immutable object, so a reader
/// never sees a service with another layer's stamp.
/// </summary>
/// <typeparam name="T">The service type.</typeparam>
internal sealed class Answered<T>
    where T : class
{
    [ThreadStatic]
    private static Answered<T>? last;

    /// <summary>
    /// Initializes a new instance of the <see cref="Answered{T}"/> class.
    /// </summary>
    /// <param name="layer">The layer the request started at.</param>
    /// <param name="changes">The registration count the service was answered under.</param>
    /// <param name="service">The service.</param>
    internal Answered(Layer layer, long changes, T service)
    {
        Layer = layer;
        Changes = changes;
        Service = service;
    }

    /// <summary>
    /// Gets or sets the last shared service of this type this thread was handed, or null before the first.
    /// </summary>
    internal static Answered<T>? Last
    {
        get => last;
        set => last = value;
    }

    /// <summary>
    /// Gets the layer the request started at.
    /// </summary>
    internal Layer Layer { get; }

    /// <summary>
    /// Gets the registration count the service was answered under.
    /// </summary>
    internal long Changes { get; }

    /// <summary>
    /// Gets the service.
    /// </summary>
    internal T Service { get; }
}
