// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The macOS host's disabled features.</summary>
public sealed partial class ChromiumDisabledFeaturesTests
{
    [Fact]
    public void OnMacOS_GraphiteAndTheOutOfProcessAudioServiceAreDisabled()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<IChromiumHost>().DisabledFeatures.Should().Equal("AudioServiceOutOfProcess", "SkiaGraphite");
    }
}
