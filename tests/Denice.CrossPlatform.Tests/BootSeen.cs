// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// What a screen fixture's run showed of its start, for the recording's boot-show checks (<see cref="BootRecording"/>), and
/// whether it flashed with a tone for the sync check (<see cref="AvSync"/>).
/// </summary>
/// <param name="Window">The window's content size in points, as the screen laid it out in None.</param>
/// <param name="EarliestReadySeconds">
/// The earliest time, in seconds of the recording, ready can have reached the boot show by the start's timeline
/// (<see cref="BootRecording.EarliestReadySeconds"/>).
/// </param>
/// <param name="FlashPath">
/// The flash's path through Chromium when the run flashed the page with a tone (<see cref="AvSync.FlashWithToneAsync"/>);
/// null when it did not.
/// </param>
internal sealed record BootSeen(SKSizeI Window, double EarliestReadySeconds, string? FlashPath = null);
