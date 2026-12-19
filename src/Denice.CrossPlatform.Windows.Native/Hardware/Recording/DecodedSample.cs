// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>One decoded sample.</summary>
/// <param name="Time">The sample time in 100 ns units.</param>
/// <param name="Data">The decoded bytes, or <see langword="null"/> when the read produced no sample.</param>
/// <param name="EndOfStream">Whether the stream ended with this read.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DecodedSample(long Time, byte[]? Data, bool EndOfStream);
