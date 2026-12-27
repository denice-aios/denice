// Copyright (c) Denice.ai. All rights reserved.

using System;
using Xunit.Sdk;

namespace Denice.TestHelpers;

/// <summary>
/// Names one requirement a test checks, by the requirement's moniker (docs/feature-release-tracking-spec.html, "Which test
/// checked which promise?": <c>[Fact, Checks("tabs-r3")]</c>). A test can carry it once per requirement it checks. The
/// build's test catalog (<see cref="TestCatalog"/>) lists each test's monikers, and eng/test-results.py records the test's
/// outcome against each of them. A moniker is lower-case letters, digits and hyphens ending in <c>-r</c> and a number, the
/// form eng/work/workitem.py gives a requirement's id; DN0124 fails the build on any other. xUnit sees each moniker as the
/// trait <c>Checks</c>, so a test filter can select the tests of one requirement. A test without the attribute checks no
/// named requirement; no existing test needs one.
/// </summary>
/// <param name="moniker">The requirement's moniker, such as <c>tabs-r3</c>.</param>
[TraitDiscoverer("Denice.TestHelpers.ChecksTraitDiscoverer", "Denice.TestHelpers")]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ChecksAttribute(string moniker) : Attribute, ITraitAttribute
{
    /// <summary>Gets the moniker of the requirement the test checks.</summary>
    public string Moniker { get; } = moniker;
}
