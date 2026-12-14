// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>A range of characters in an utterance's text: where it starts and how many characters it covers.</summary>
/// <param name="Location">The index of the first character.</param>
/// <param name="Length">The number of characters.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct TextRange(long Location, long Length);
