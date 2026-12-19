// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// A shared <typeparamref name="T"/> once handed out (or, as <see cref="Items{T}"/>, the items of a type), the layer it was
/// answered from, and the registration count of that layer's chain it was answered under. It is kept on the layer the
/// request started at (<see cref="Layer.Answer{T}"/>), so tests running side by side on their own layers never evict each
/// other's answer, and any thread, one that never asked before included (Core Audio's real-time thread, the frames
/// thread), reads it with no lock and no thread-static storage, which the runtime makes on a thread's first use. It is
/// handed back while the request starts at the same layer and nothing in that chain has changed since. Each is one
/// immutable object, so a reader never sees a service with another layer's stamp.
/// </summary>
/// <typeparam name="T">The service type.</typeparam>
internal sealed class Answered<T>
    where T : class
{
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

    /// <summary>
    /// Whether this answer still holds for a request starting at <paramref name="layer"/> under <paramref name="changes"/>.
    /// </summary>
    /// <param name="layer">The layer the request starts at.</param>
    /// <param name="changes">The registration count of that layer's chain now.</param>
    /// <returns><see langword="true"/> when the service can be handed back as it is.</returns>
    [AllocationFree]
    internal bool Holds(Layer layer, long changes) => ReferenceEquals(Layer, layer) && Changes == changes;
}
