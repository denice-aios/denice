// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>A created AudioConverter and the priming its output carries.</summary>
/// <param name="Converter">The converter, which only <see cref="IAudioToolbox"/> reads.</param>
/// <param name="PrimeLeadingFrames">The leading priming frames, from kAudioConverterPrimeInfo.</param>
/// <param name="PrimeTrailingFrames">The trailing priming frames.</param>
public sealed record OpenedConverter([property: AllocationFree] Handle Converter, int PrimeLeadingFrames, int PrimeTrailingFrames);
