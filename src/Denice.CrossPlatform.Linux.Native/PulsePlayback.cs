// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>One of DENICE's own playback streams (<see cref="IPulseClient.OpenPlayback"/>).</summary>
/// <param name="StreamName">The stream's name.</param>
/// <param name="Channels">The channels.</param>
/// <param name="Buffer">The buffer lengths.</param>
/// <param name="MaximumFramesPerFill">The most frames one <see cref="IPulsePlaybackSource.Fill"/> receives.</param>
public sealed record PulsePlayback(string StreamName, int Channels, PulseBufferLengths Buffer, int MaximumFramesPerFill);
