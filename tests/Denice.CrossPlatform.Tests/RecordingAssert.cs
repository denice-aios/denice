// Copyright (c) Denice.ai. All rights reserved.

using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Requires a recording with no error, and on failure shows the whole error: a recording error carries its drain or drop
/// trace on later lines, which Assert.Null cuts to its first words.
/// </summary>
internal static class RecordingAssert
{
    /// <summary>Requires that the recording has no error.</summary>
    /// <param name="error">The recording's error, if any.</param>
    internal static void NoError(string? error) => Assert.True(error is null, "The recording failed: " + error);
}
