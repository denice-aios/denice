// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>One import slot <see cref="IImagePatcher.RebindImage"/> rewrote.</summary>
/// <param name="Name">The symbol.</param>
/// <param name="Slot">The slot's address.</param>
/// <param name="Original">What the slot held before.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ReboundSlot(string Name, nint Slot, nint Original);
