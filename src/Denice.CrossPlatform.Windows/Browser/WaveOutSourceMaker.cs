// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>Makes the source of one redirected wave-out handle; registered in Windows's <c>PlatformServices.Register</c>.</summary>
/// <param name="channels">The handle's channel count.</param>
/// <param name="bits">The handle's bits per sample.</param>
/// <param name="completion">The handle's completion event, or zero for none.</param>
/// <returns>The source, owned by the redirection until the handle closes.</returns>
internal delegate WaveOutSource WaveOutSourceMaker(int channels, int bits, nint completion);
