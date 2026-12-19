// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's cameras' door (<see cref="IOrbCameras"/>): today one camera, the main camera (<see cref="MainCamera"/>), which
/// the run's frames play. A zoom of a camera the orb does not have, or one not greater than 0, is refused at once.
/// Registered once in the desktop's Registration.Register. Thread-safe.
/// </summary>
internal sealed class OrbCameras : IOrbCameras
{
    /// <summary>Initializes a new instance of the <see cref="OrbCameras"/> class: the one door, made only in the desktop's Register method.</summary>
    internal OrbCameras()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<OrbCamera> Cameras => [ServiceLookup.Get<MainCamera>().Camera];

    /// <inheritdoc />
    public Task ZoomAsync(OrbCameraZoom zoom, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(zoom);
        MainCamera main = ServiceLookup.Get<MainCamera>();
        if (!string.Equals(zoom.Camera, main.Camera.Name, StringComparison.Ordinal))
        {
            return Task.FromException(new ArgumentException($"The orb has no camera {zoom.Camera}.", nameof(zoom)));
        }

        return zoom.Zoom > 0 && !double.IsInfinity(zoom.Zoom) && zoom.Over >= TimeSpan.Zero
            ? main.Ask(zoom, cancel)
            : Task.FromException(new ArgumentOutOfRangeException(nameof(zoom), zoom, "A zoom is a share greater than 0, over no less than nothing."));
    }
}
