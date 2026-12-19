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
/// comments only. The settings providers work there exactly as in production, on the test run's files, never the
/// developer's.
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
    public void OnARealLayer_EverySettingReadsItsShippedDefault_FromTheTestRunsSettings()
    {
        using TestLayer real = TestLookup.BeginReal();
        real.Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Channel));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable");
        ServiceLookup.Get<ISettings>().Describe(SampleSettings.Channel).Should().Be(
            new SettingValue(SampleSettings.Channel, "stable", new SettingsProviderId("shipped"), File, null, null));
    }

    [Fact]
    public void OnARealLayer_AChange_IsWrittenIntoTheTestRunsHome()
    {
        using TestLayer real = TestLookup.BeginReal();
        real.Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Interval));
        string file = Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings.yaml");

        try
        {
            ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "12").Should().BeOfType<Ok<SettingValue>>();

            file.Should().Be(Path.Combine(RunFolder, "settings.yaml"));
            ServiceLookup.Get<IFileReader>().ReadAllText(file).Should().EndWith("\nsample.checkIntervalHours: 12\n");
            ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(System.TimeSpan.FromHours(12));
        }
        finally
        {
            // The test run's settings are shared by every real layer in this process: put the shipped value back.
            ServiceLookup.Get<ISettings>().Reset(SampleSettings.Interval);
        }
    }
}
