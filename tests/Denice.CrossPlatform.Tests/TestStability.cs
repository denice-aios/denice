// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The traits that flag a test as unstable and name why, with the issue that tracks it: one definition for every fixture
/// that carries them. A flag only: a flagged test still runs in its category and still gates. The Linux GPU job's step
/// summary names each failed test that carries it, with its <see cref="CauseTrait"/>, read from the test assembly through
/// <see cref="UnstableTestsListing"/>.
/// </summary>
internal static class TestStability
{
    /// <summary>The trait whose value says whether a test is stable.</summary>
    internal const string Trait = "Stability";

    /// <summary>The <see cref="Trait"/> value of a flagged test.</summary>
    internal const string Unstable = "Unstable";

    /// <summary>The trait naming why an <see cref="Unstable"/> test is flagged, with the issue that tracks it.</summary>
    internal const string CauseTrait = "UnstableCause";

    /// <summary>
    /// The trait holding the text a failed test's own output carries when its <see cref="CauseTrait"/> is what failed it. The
    /// step summary names the cause only for a failure whose output contains it, so any other failure is read on its own.
    /// </summary>
    internal const string SignatureTrait = "UnstableSignature";

    /// <summary>
    /// The test executable's argument that writes each <see cref="Unstable"/> test's full name, cause and signature,
    /// tab-separated, one per line. eng/run-linux-desktop-smoke.sh passes it.
    /// </summary>
    internal const string UnstableTestsListing = "unstable-tests";
}
