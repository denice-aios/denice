// Copyright (c) Denice.ai. All rights reserved.

using System;
using Xunit.Sdk;

namespace Denice.TestHelpers;

/// <summary>
/// Flags a test as unstable for one known cause: why it fails, the issue that tracks it, and the text the failure's message
/// carries when that cause is what failed it. A test can carry it once per known cause, each with its own issue and
/// signature, so the three can never get out of step. A flag never skips a test: it still runs in its category and gates.
/// After a failed run, CI reruns a failed test once, alone, only when the failure's message carries the signature of one of
/// its causes (eng/rerun-unstable-tests.py, which reads the causes through <see cref="UnstableTests"/>). xUnit sees each flagged test
/// with the trait <c>Stability=Unstable</c> and one <c>UnstableCause</c> trait per cause.
/// </summary>
/// <param name="cause">Why the test fails: what goes wrong, in a few words.</param>
/// <param name="issue">The issue that tracks the cause: its URL.</param>
/// <param name="signature">
/// Text the failure's message (the failing check's own message, not the test's log) carries when this cause is what failed
/// it, and that no other failure of the test carries. A failure whose message carries no signature of the test's causes is
/// never rerun.
/// </param>
[TraitDiscoverer("Denice.TestHelpers.UnstableTraitDiscoverer", "Denice.TestHelpers")]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class UnstableAttribute(string cause, string issue, string signature) : Attribute, ITraitAttribute
{
    /// <summary>Gets why the test fails.</summary>
    public string Cause { get; } = cause;

    /// <summary>Gets the URL of the issue that tracks the cause.</summary>
    public string Issue { get; } = issue;

    /// <summary>Gets the text the failure's message carries when this cause is what failed it.</summary>
    public string Signature { get; } = signature;
}
