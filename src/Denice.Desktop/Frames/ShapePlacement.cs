// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>Where an object stands: its 3D position, its facing and its size, in its layer's units.</summary>
/// <param name="Position">Its centre.</param>
/// <param name="Facing">Its facing: the turn from its base's plane (x across, y up, facing the viewer) to how it stands.</param>
/// <param name="Size">Its size: one of its base's units, in its layer's units.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ShapePlacement(Vector3 Position, Quaternion Facing, float Size)
{
    /// <summary>Gets an object at the centre, facing the viewer, of a size.</summary>
    /// <param name="size">The size.</param>
    /// <returns>The placement.</returns>
    internal static ShapePlacement Centred(float size) => new(Vector3.Zero, Quaternion.Identity, size);

    /// <summary>Gets the transform from the object's own units to its layer's, turned by a turn of its own first.</summary>
    /// <param name="turn">Its turn now, about its own centre.</param>
    /// <returns>The transform.</returns>
    internal Matrix4x4 World(Quaternion turn) =>
        Matrix4x4.CreateScale(Size) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Facing * turn)) * Matrix4x4.CreateTranslation(Position);
}
