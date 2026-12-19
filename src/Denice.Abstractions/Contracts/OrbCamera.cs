// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One of the orb's cameras (<see cref="IOrbCameras"/>; Tim, Dec 16: cameras are a list, today one, the main camera): where it
/// sits in 3D around the orb and which way it faces, whether it is locked, and its zoom. A locked camera never moves, pans or
/// rotates in 3D space; its zoom is never locked. A camera that is not locked may later move in any direction and rotate
/// fully.
/// </summary>
/// <param name="Name">The camera's name, as a script names it: <c>main</c>.</param>
/// <param name="Position">Where the camera sits, in the orb's own units from the orb's centre; +z is toward the viewer.</param>
/// <param name="Rotation">Which way the camera faces: <see cref="Quaternion.Identity"/> looks along -z, at the orb's centre from in front.</param>
/// <param name="Locked">Whether the camera is locked: it never moves, pans or rotates.</param>
public sealed record OrbCamera(string Name, Vector3 Position, Quaternion Rotation, bool Locked)
{
    /// <summary>Gets why the camera refuses a motion in 3D space, or <see langword="null"/> when it takes it.</summary>
    /// <param name="motion">The motion asked of it.</param>
    /// <returns>The reason, such as <c>camera main is locked: it never moves</c>, or <see langword="null"/>.</returns>
    public string? Refusal(OrbCameraMotion motion) => Locked
        ? $"camera {Name} is locked: it never {motion switch { OrbCameraMotion.Move => "moves", OrbCameraMotion.Pan => "pans", _ => "rotates" }}"
        : null;
}
