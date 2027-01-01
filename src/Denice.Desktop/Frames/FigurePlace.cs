// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>A figure as one frame places it (<see cref="OrbBody"/>): the figure, its coin's turns and its sway.</summary>
/// <param name="Figure">The figure.</param>
/// <param name="Turns">Its coin's turns about the upright axis, in full turns: a logo that flips shows its back from half a turn.</param>
/// <param name="Sway">Its sway about the upright axis, in radians: a held text's.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FigurePlace(OrbFigure Figure, double Turns, double Sway)
{
    /// <summary>Gets the figure's turn: its coin's turns and its sway, both about the upright axis.</summary>
    internal Matrix4x4 Turn => Matrix4x4.CreateFromQuaternion(OrbCoin.Turn(Turns + (Sway / (2 * Math.PI))));

    /// <summary>
    /// Gets how far a logo that flips has become its back, 0..1, by its coin's angle: none facing the viewer, all of it with
    /// its back to the viewer, half side on.
    /// </summary>
    internal double Flipped => Figure.Back is null ? 0 : (1 - Math.Cos(2 * Math.PI * Turns)) / 2;
}
