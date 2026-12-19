// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>A motion of an orb camera in 3D space (<see cref="OrbCamera"/>), which a locked camera refuses; zoom is not one.</summary>
public enum OrbCameraMotion
{
    /// <summary>Moving the camera to another place.</summary>
    Move,

    /// <summary>Panning the camera: turning it to look across.</summary>
    Pan,

    /// <summary>Rotating the camera about any axis.</summary>
    Rotate,
}
