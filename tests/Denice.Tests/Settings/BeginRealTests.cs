// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// A real layer (<see cref="TestLookup.BeginReal"/>) sits directly on production with the real file system, and its
/// per-user data folder is in the test run's home on disk (<see cref="TestLookup.RunHome"/>), whose settings.yaml holds
/// comments only. Its manager reads through to production's, whose Local provider reads the test run's files, never the
/// developer's; a change goes to the layer's Test provider and leaves that file as it was.
/// </summary>
public sealed class BeginRealTests
{
    private static readonly SettingsProviderId File = new("settings.yaml");

    // The platform's per-user data folder inside the test run's home.
    private static string RunFolder =>
        Path.Combine(TestLookup.RunHome(), ServiceLookup.Process.Production<IPlatformFileSystem>().UserDataFolder.RelativePath);

    [Fact]
    public void ARealLayer_KeepsItsUserDataFolderInTheTestRunsHome_AndAnOrdinaryLayer_InMemory()
    {
        using (TestLookup.Begin(Unfaked.Production))
        {
            Path.GetFileName(ServiceLookup.Get<IUserDataFolder>().Path).Should().Be(TestLookup.UserDataFolderName);
        }

        using TestLayer real = TestLookup.BeginReal();
        ServiceLookup.Get<IUserDataFolder>().Path.Should().Be(RunFolder);
        ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings.yaml"))
            .Should().StartWith("#", "the test run's settings.yaml is on the real disk and sets nothing");
    }

    [Fact]
    public void OnARealLayer_EverySettingReadsItsShippedDefault_ThroughTheTestRunsSettings()
    {
        TestLookup.DeclareSettings([SampleSettings.Channel]);
        using TestLayer real = TestLookup.BeginReal();

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable");
        ServiceLookup.Process.Production<ISettingsManager>().Describe(SampleSettings.Channel).Should().Be(
            new SettingValue(SampleSettings.Channel, "stable", new SettingsProviderId("shipped"), File, null));
    }

    [Fact]
    public void OnARealLayer_AChange_GoesToTheTestProvider_AndLeavesTheTestRunsFileAsItWas()
    {
        TestLookup.DeclareSettings([SampleSettings.Interval]);
        using TestLayer real = TestLookup.BeginReal();
        string file = Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings.yaml");
        string before = ServiceLookup.Get<IFileReader>().ReadAllText(file);

        ServiceLookup.Get<ISettingsManager>().Change(SampleSettings.Interval, "12").Should().BeOfType<Ok<SettingValue>>()
            .Which.Value.WritesTo.Should().Be(new SettingsProviderId("test"));

        file.Should().Be(Path.Combine(RunFolder, "settings.yaml"));
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(System.TimeSpan.FromHours(12));
        ServiceLookup.Get<IFileReader>().ReadAllText(file).Should().Be(before);
    }
}
