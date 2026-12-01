// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The traits that flag a test as unstable and name why, with the issue that tracks it: one definition for every fixture
/// that carries them.
/// </summary>
internal static class TestStability
{
    /// <summary>The trait whose value says whether a test is stable.</summary>
    internal const string Trait = "Stability";

    /// <summary>The <see cref="Trait"/> value of a flagged test.</summary>
    internal const string Unstable = "Unstable";

    /// <summary>The trait naming why an <see cref="Unstable"/> test is flagged, with the issue that tracks it.</summary>
    internal const string CauseTrait = "UnstableCause";
}
