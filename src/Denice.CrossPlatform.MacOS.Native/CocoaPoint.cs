// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>The native Cocoa <c>CGPoint</c> layout an Objective-C message takes or returns.</summary>
/// <param name="X">The horizontal coordinate.</param>
/// <param name="Y">The vertical coordinate.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CocoaPoint(double X, double Y);
