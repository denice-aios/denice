// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>What a screen fixture's run showed of its start, for the recording's boot-show checks (<see cref="BootRecording"/>).</summary>
/// <param name="Window">The window's content size in points, as the screen laid it out in None.</param>
/// <param name="JitterSeconds">When the boot show's jitter started, in seconds of the recording.</param>
internal sealed record BootSeen(SKSizeI Window, double JitterSeconds);
