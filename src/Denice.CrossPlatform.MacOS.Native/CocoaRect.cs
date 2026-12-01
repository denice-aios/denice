// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>The native Cocoa <c>CGRect</c> layout an Objective-C message takes or returns.</summary>
/// <param name="Origin">The origin.</param>
/// <param name="Size">The size.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CocoaRect(CocoaPoint Origin, CocoaSize Size);
