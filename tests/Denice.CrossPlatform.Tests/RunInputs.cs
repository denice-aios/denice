// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Gives a test's desktop run its input, the run settings (run-inputs-are-settings): where it records (recording.outputPath), as the
/// command line gives it to Denice. How long a run lasts is its Diagnostics script's, or the test's own end.
/// </summary>
internal static class RunInputs
{
    /// <summary>Overrides recording.outputPath with the test's value.</summary>
    /// <param name="settings">The test layer's settings instructions (<see cref="TestLayer.Settings"/>).</param>
    /// <param name="recording">The new MP4 file the run records to, or <see langword="null"/> to record nothing.</param>
    /// <returns>The instructions, for the next one.</returns>
    internal static TestSettings Run(this TestSettings settings, string? recording)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Override(RunSettings.RecordingOutputPath, recording);
    }
}
