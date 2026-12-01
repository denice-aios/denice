// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>One method replacement for <see cref="IObjectiveCRuntime.ReplaceMethods"/>.</summary>
/// <param name="Selector">The selector whose entries are replaced.</param>
/// <param name="Implementation">The replacement implementation.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct MethodReplacement(nint Selector, nint Implementation);
