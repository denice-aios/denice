// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// A test layer that fails what it does not fake still has the settings services (Tim: "Core services must be setup"): the
/// settings assembly's own registration runs on the layer, with production's registered settings and the layer's own test
/// provider on top; the settings.yaml provider reads the user data folder the test fakes
/// (<see cref="FakeUserDataFolder"/>), and every other service it does not fake still fails by name.
/// </summary>
public sealed class FailLayerSettingsTests
{
    [Fact]
    public void TestSettings_WorkOnALayerThatFailsWhatItDoesNotFake()
    {
        using TestLayer t = FakeUserDataFolder.Use(TestLookup.Begin(Unfaked.Fail)).Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Enabled, SampleSettings.Interval));

        _ = t.Settings(s => s.Override(SampleSettings.Enabled, false));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse("the test provider answers on top");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(SampleSettings.Interval.Default, "a setting the test does not name reads what ships");
        ServiceLookup.Get<ISettings>().Describe(SampleSettings.Enabled).Text.Should().Be("false");
        ServiceLookup.Get<ISettingsCatalog>().Find(SampleSettings.Enabled.Name).Should().Be(SampleSettings.Enabled);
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
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Enabled));

        _ = t.Settings(s => s.Override(SampleSettings.Enabled, false));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();
    }
}
