// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// Test orb cameras: the main camera, locked, as the desktop has it; each zoom asked is added to the test's list, in order,
/// and reached at once.
/// </summary>
public sealed class TestOrbCameras : IOrbCameras
{
    private readonly List<OrbCameraZoom> _asked;

    private TestOrbCameras(List<OrbCameraZoom> asked) => _asked = asked;

    /// <inheritdoc />
    public IReadOnlyList<OrbCamera> Cameras { get; } = [new OrbCamera("main", new Vector3(0, 0, 50), Quaternion.Identity, Locked: true)];

    /// <inheritdoc />
    public Task ZoomAsync(OrbCameraZoom zoom, CancellationToken cancel)
    {
        _asked.Add(zoom);
        return Task.CompletedTask;
    }

    /// <summary>Creates cameras that reach each zoom at once.</summary>
    /// <param name="asked">Where they add each zoom asked for.</param>
    /// <returns>The cameras.</returns>
    internal static IOrbCameras Reaching(List<OrbCameraZoom> asked) => new TestOrbCameras(asked);
}
