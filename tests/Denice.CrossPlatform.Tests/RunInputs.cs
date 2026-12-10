// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Gives a test's desktop run its inputs, the run settings (run-inputs-are-settings): where it records (run.record) and
/// how long it lasts (run.duration), as the command line gives them to Denice.
/// </summary>
internal static class RunInputs
{
    /// <summary>Overrides run.record and run.duration with the test's values.</summary>
    /// <param name="settings">The test layer's settings instructions (<see cref="TestLayer.Settings"/>).</param>
    /// <param name="recording">The new MP4 file the run records to, or <see langword="null"/> to record nothing.</param>
    /// <param name="seconds">How long the run lasts from its first application page, or <see langword="null"/> until it is closed.</param>
    /// <returns>The instructions, for the next one.</returns>
    internal static TestSettings Run(this TestSettings settings, string? recording, double? seconds = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings
            .Override(RunSettings.Record, recording)
            .Override(RunSettings.Duration, seconds is { } duration ? TimeSpan.FromSeconds(duration) : null);
    }
}
