// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>A decoded audio stream's format.</summary>
/// <param name="SampleRate">The sample rate.</param>
/// <param name="Channels">The channel count.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DecodedAudioFormat(int SampleRate, int Channels);
