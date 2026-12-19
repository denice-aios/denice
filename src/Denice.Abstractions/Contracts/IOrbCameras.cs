// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The orb's cameras (Tim, Dec 16: "cameras are an array"): today one, the main camera, locked at today's view, head-on. Zoom
/// is a share of the original size (100% is today's size) and grows the orb about its slot's centre, inside the layout's orb
/// area, never past where the orb fills the area: a zoom asked beyond that stops there, and the run's output says so. The orb
/// is the page's background and is never clipped; the page's layout does not change with zoom. A run that never zooms shows
/// today's view exactly. Thread-safe.
/// </summary>
public interface IOrbCameras
{
    /// <summary>Gets the cameras, the main camera first.</summary>
    IReadOnlyList<OrbCamera> Cameras { get; }

    /// <summary>Asks a camera for a zoom; a later zoom replaces one still changing, from where it has reached.</summary>
    /// <param name="zoom">The camera, the zoom and how long the change takes.</param>
    /// <param name="cancel">Stops waiting for the change; the camera keeps the zoom it has reached.</param>
    /// <returns>A task that completes when the camera has reached the zoom, or as near as the orb's area lets it.</returns>
    Task ZoomAsync(OrbCameraZoom zoom, CancellationToken cancel);
}
