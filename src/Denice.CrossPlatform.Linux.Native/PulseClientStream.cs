// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>One of DENICE's own playback streams as <see cref="IPulseClient.OpenPlayback"/> hands it out.</summary>
/// <param name="Value">The stream.</param>
internal sealed record PulseClientStream(PulseClientPlayback Value) : Handle<PulseClientPlayback>(Value);
