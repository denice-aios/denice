// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// A redirected wave-out handle's state as the mixer holds it: made once per handle and kept by it, so the same handle
/// joins and leaves the mixer.
/// </summary>
/// <param name="Value">The wave-out handle's state.</param>
internal sealed record WaveOutMixerStream(WaveOutSource Value) : Handle<WaveOutSource>(Value);
