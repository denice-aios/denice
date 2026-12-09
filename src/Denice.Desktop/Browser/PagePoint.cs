// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Browser;

/// <summary>A point on the page, in the page's pixels: where the pointer is, or where the page saw it.</summary>
/// <param name="X">The horizontal coordinate.</param>
/// <param name="Y">The vertical coordinate.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PagePoint(int X, int Y);
