// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>The native Cocoa <c>NSRange</c> layout an Objective-C message takes or returns.</summary>
/// <param name="Location">The first index.</param>
/// <param name="Length">The length.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CocoaRange(nuint Location, nuint Length);
