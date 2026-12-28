// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.TestHelpers;

/// <summary>
/// Records a test's name before it was renamed, so the test keeps its history (docs/feature-release-tracking-spec.html,
/// "Which test checked which promise?": "RenamedFrom carries the old entry's origin to the new name (test renames)").
/// The build's test catalog (<see cref="TestCatalog"/>) writes it beside the test's new name; the ledger matches it to
/// exactly one test of the previous catalog. A test is renamed once at a time, so a test carries it at most once, and
/// a test that was never renamed carries none.
/// </summary>
/// <param name="previousName">The test's name before the rename, as the previous catalog lists it: its class's full name,
/// a dot and the method's name.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RenamedFromAttribute(string previousName) : Attribute
{
    /// <summary>Gets the test's name before the rename.</summary>
    public string PreviousName { get; } = previousName;
}
