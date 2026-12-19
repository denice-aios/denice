// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>One point of a figure the orb's core becomes (<see cref="OrbFigure"/>), and its light.</summary>
/// <param name="At">Where it lies, in the figure's units: -1..1 across, y up, toward the viewer.</param>
/// <param name="Light">Its light in the orb.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FigurePoint(Vector3 At, SKColor Light);
