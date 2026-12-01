// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>The format of a rendered speech buffer.</summary>
/// <param name="SampleRate">The sample rate.</param>
/// <param name="CommonFormat">The <c>AVAudioCommonFormat</c>: 1 for 32-bit float, 3 for 16-bit integer.</param>
/// <param name="BytesPerFrame">The bytes per frame of its stream description.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SpeechBufferFormat(double SampleRate, long CommonFormat, int BytesPerFrame);
