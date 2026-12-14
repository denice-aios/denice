// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>One import of another image that <see cref="IAudioToolbox.RedirectOutputUnits"/> replaced, for the trace.</summary>
/// <param name="Symbol">The imported symbol.</param>
/// <param name="Detail">Where the slot is and what it held before, as text.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ReboundImport(string Symbol, string Detail);
