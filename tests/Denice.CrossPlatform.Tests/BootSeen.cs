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
/// <param name="FlashEvidence">
/// When the run flashed the page with a tone, the flash's path through Chromium (<see cref="AvSync.FlashWithToneAsync"/>)
/// and the host's frame loop after its press (<see cref="Denice.Abstractions.Contracts.IPlatformDesktop.FrameTimeline"/>);
/// null when it did not.
/// </param>
internal sealed record BootSeen(SKSizeI Window, double EarliestReadySeconds, string? FlashEvidence = null);
