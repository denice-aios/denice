// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// A test layer that fails what it does not fake still has the settings services (Tim: "Core services must be setup"): its
/// own real manager, with the Test provider on top of a read-through to production's manager, which holds production's
/// declarations and any a fixture declares on it first; and every other service it does not fake still fails by name.
/// </summary>
public sealed class FailLayerSettingsTests
{
    [Fact]
    public void TestSettings_WorkOnALayerThatFailsWhatItDoesNotFake()
    {
        TestLookup.DeclareSettings([SampleSettings.Enabled, SampleSettings.Interval]);
        using TestLayer t = FakeUserDataFolder.Use(TestLookup.Begin(Unfaked.Fail));

        _ = t.Settings(s => s.Override(SampleSettings.Enabled, false));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse("the test provider answers on top");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(6), "a setting the test does not name reads through");
        ServiceLookup.Get<ISettingsManager>().Describe(SampleSettings.Enabled).Value.Should().Be(false);
        ServiceLookup.Get<ISettings>().Find(SampleSettings.Enabled.Name).Should().BeSameAs(SampleSettings.Enabled);
    }

    [Fact]
    public void AnUnrelatedServiceTheLayerDoesNotFake_StillFailsByName()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail);
        _ = ServiceLookup.Get<ISettings>();

        Action get = () => ServiceLookup.Get<IFileReader>();

        get.Should().Throw<ServiceRegistrationException>().WithMessage("*IFileReader: not faked*");
    }

    [Fact]
    public void ALayerThatFallsThrough_KeepsItsTestProviderOnItself()
    {
        TestLookup.DeclareSettings([SampleSettings.Enabled]);
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        _ = t.Settings(s => s.Override(SampleSettings.Enabled, false));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();
    }
}
