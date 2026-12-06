// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>A layer's picture the frames thread draws, and the browser frame's visible rectangle in it.</summary>
/// <param name="Picture">The layer's picture, 0 to <see cref="LayerPictures.Count"/> - 1.</param>
/// <param name="Visible">The visible rectangle in pixels of the picture.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PictureSource(int Picture, SKRect Visible);
