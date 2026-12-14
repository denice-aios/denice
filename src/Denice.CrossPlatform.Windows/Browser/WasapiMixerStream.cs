// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// A DENICE IAudioClient's state as the mixer holds it: made once per client and kept by it, so the same handle joins and
/// leaves the mixer.
/// </summary>
/// <param name="Value">The client's state.</param>
internal sealed record WasapiMixerStream(RedirectedClientSource Value) : Handle<RedirectedClientSource>(Value);
