// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Recording;

/// <summary>One planned write to an audio track.</summary>
/// <param name="Kind">What to write.</param>
/// <param name="Position">The first sample position of the write.</param>
/// <param name="Frames">The sample frames to write.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct AudioWrite(AudioWriteKind Kind, long Position, int Frames);
