// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// A macOS redirected stream as the mixer holds it: made once per stream and kept by it, so the same handle joins and
/// leaves the mixer.
/// </summary>
/// <param name="Value">The redirected stream.</param>
internal sealed record MacMixerStream(RedirectedStream Value) : Handle<RedirectedStream>(Value);
