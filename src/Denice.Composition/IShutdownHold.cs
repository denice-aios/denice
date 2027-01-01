// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// Keeps a service undisposed when its layer ends, while something outside .NET may still use it: such as the desktop's
/// window, frames thread and mixer when Chromium did not close, whose callbacks may still reach them. The process's exit
/// then reclaims it. Added with <see cref="Registrar.Add{T}"/>; the layer asks every hold it reaches about each service
/// before it disposes it, while the layer is still current.
/// </summary>
public interface IShutdownHold
{
    /// <summary>
    /// Gets why <paramref name="service"/> is kept undisposed, or null when it may be disposed.
    /// </summary>
    /// <param name="service">A service the ending layer built and kept.</param>
    /// <returns>Why it is kept, or null. It never throws: it answers from what it already knows.</returns>
    string? Keeps(object service);
}
