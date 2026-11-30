// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>An <c>AURenderCallbackStruct</c>: the render procedure an audio unit's client registered, and its context.</summary>
/// <param name="Procedure">The AURenderCallback.</param>
/// <param name="Context">Its refCon.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct AudioRenderCallback(nint Procedure, nint Context);
