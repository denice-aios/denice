// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>An AudioConverter as <see cref="IAudioToolbox.CreateConverter"/> hands it out, in an <see cref="OpenedConverter"/>.</summary>
/// <param name="Value">The owning converter handle.</param>
internal sealed record ConverterReference(AudioConverterHandle Value) : Handle<AudioConverterHandle>(Value);
