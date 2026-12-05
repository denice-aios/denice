// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser's one <c>--disable-features</c> switch: Chromium keeps only the last switch of a name, so the shared
/// feature and the OS's are joined into one value.
/// </summary>
public sealed partial class ChromiumDisabledFeaturesTests
{
    [Fact]
    public void TheSharedFeatureAndTheOsFeatures_AreOneCommaSeparatedValue() =>
        CefChromiumRuntime.DisabledFeatures(loadsExtension: true, ["AudioServiceOutOfProcess", "SkiaGraphite"])
            .Should().Be("DisableLoadExtensionCommandLineSwitch,AudioServiceOutOfProcess,SkiaGraphite");

    [Fact]
    public void WithoutTheExtension_OnlyTheOsFeaturesAreDisabled() =>
        CefChromiumRuntime.DisabledFeatures(loadsExtension: false, ["SkiaGraphite"]).Should().Be("SkiaGraphite");

    [Fact]
    public void WithNothingToDisable_ThereIsNoSwitch() =>
        CefChromiumRuntime.DisabledFeatures(loadsExtension: false, []).Should().BeNull();
}
