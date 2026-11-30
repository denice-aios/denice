// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Tests;

/// <summary>A fake Cocoa event: its type, location in window points, click count and whether it is the window's.</summary>
/// <param name="Type">The NSEventType.</param>
/// <param name="X">The horizontal location in points.</param>
/// <param name="Y">The vertical location in points, from the bottom.</param>
/// <param name="Clicks">The click count.</param>
/// <param name="Own">Whether the event belongs to the window.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FakeCocoaEvent(int Type, double X, double Y, int Clicks = 1, bool Own = true);
