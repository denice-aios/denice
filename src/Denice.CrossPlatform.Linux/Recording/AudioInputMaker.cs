// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>Makes the recorder's audio track input over the graph's configured audio appsrc.</summary>
/// <param name="source">The audio appsrc.</param>
/// <returns>The input.</returns>
internal delegate IAudioTrackInput AudioInputMaker(nint source);
