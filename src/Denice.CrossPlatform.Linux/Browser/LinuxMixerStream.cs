// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// A Linux stream as the mixer holds it: made once per stream and kept by it, so the same handle joins and leaves the
/// mixer.
/// </summary>
/// <param name="Value">The stream.</param>
internal sealed record LinuxMixerStream(RedirectedStream Value) : Handle<RedirectedStream>(Value);
