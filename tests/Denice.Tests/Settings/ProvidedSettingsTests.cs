// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The one door, <see cref="ISettings"/>, over production's providers unchanged and the test layer's one test provider on
/// top: a read asks the providers that hold the setting from the top down and the first answer that is not pass through
/// decides; Describe tells where the value came from, where a change is saved, what overrides it and what waits for a
/// restart; Change checks once and writes to the highest writable provider, returning a refusal; listeners hear only when the value code reads
/// changes.
/// </summary>
public sealed class ProvidedSettingsTests
{
    private const string UnsetVariable = "DENICE_TEST_FOLDER_THAT_IS_NEVER_SET";

    private static readonly SettingsProviderId Shipped = new("shipped");
    private static readonly SettingsProviderId File = new("settings.yaml");
    private static readonly SettingsProviderId Test = new("test 2"); // the test layer sits at depth 2, on the test process's own layer

    [Fact]
    public void TheProviders_AreShippedThenTheFileThenTheDiagnosticsScriptThenTheCommandLine_WithTheTestProviderOnTop()
    {
        using var bed = SettingsTestBed.Begin();

        ServiceLookup.All<ISettingsProvider>().Select(provider => provider.Id.Value)
            .Should().Equal("shipped", "settings.yaml", "diagnostics-script", "command-line", "test 2");
        ServiceLookup.Get<ISettings>().Provider(File).Should().Be(new SettingsProviderInfo("settings.yaml", Writable: true));
        ServiceLookup.Get<ISettings>().Provider(Shipped).Should().Be(new SettingsProviderInfo("shipped", Writable: false));
        FluentActions.Invoking(() => ServiceLookup.Get<ISettings>().Provider(new SettingsProviderId("server"))).Should()
            .Throw<InvalidOperationException>().WithMessage("No settings provider has the id server.");
    }

    [Fact]
    public void WithNothingSet_EverySettingReadsWhatShips()
    {
        using var bed = SettingsTestBed.Begin();

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(6));
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Record).Should().BeNull();
        ServiceLookup.Get<ISettings>().Describe(SampleSettings.Interval).Should().Be(
            new SettingValue(SampleSettings.Interval, "6", Shipped, File, null, null));
        ServiceLookup.Get<ISettings>().Describe(SampleSettings.Record).Should().Be(
            new SettingValue(SampleSettings.Record, string.Empty, Shipped, null, null, null));
    }

    [Fact]
    public void TheFile_WinsOverWhatShips()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.channel: internal\n");

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");
        ServiceLookup.Get<ISettings>().Describe(SampleSettings.Channel).From.Should().Be(File);
    }

    [Fact]
    public void TheTestProvider_Overrides_Halts_AndPassesThrough()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Channel, "internal");

        bed.Layer.Settings(s => s.Override(SampleSettings.Channel, "pre-release").Halt(SampleSettings.Enabled));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("pre-release");
        ServiceLookup.Get<ISettings>().Describe(SampleSettings.Channel).Should().Be(
            new SettingValue(SampleSettings.Channel, "pre-release", Test, File, Test, null));
        FluentActions.Invoking(() => ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled)).Should().Throw<InvalidOperationException>()
            .WithMessage("sample.enabled is halted by the test 2 settings provider.");

        bed.Layer.Settings(s => s.PassThrough(SampleSettings.Channel));
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");
    }

    [Fact]
    public void ATestsInstructions_StayOnItsLayer()
    {
        using (var bed = SettingsTestBed.Begin())
        {
            bed.Layer.Settings(s => s.Override(SampleSettings.Enabled, false));
            ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();
        }

        using var next = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();
    }

    [Fact]
    public void ARestartSetting_KeepsTheValueItStartedWith_AndAChangeWaitsForTheRestart()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.gpuProcess: in-process\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.GpuProcess).Should().Be("in-process");

        Result<SettingValue> changed = ServiceLookup.Get<ISettings>().Change(SampleSettings.GpuProcess, "own-process");

        changed.Should().Be(new Ok<SettingValue>(new SettingValue(SampleSettings.GpuProcess, "in-process", File, File, null, "own-process")));
        ServiceLookup.Get<ISettings>().Read(SampleSettings.GpuProcess).Should().Be("in-process");
        SettingsTestBed.Read().Should().EndWith("\nsample.gpuProcess: own-process\n");

        ServiceLookup.Get<ISettings>().Reset(SampleSettings.GpuProcess).Should().BeOfType<Ok<SettingValue>>().Which.Value.PendingText.Should().Be("own-process", "after the restart the shipped value applies");
        ServiceLookup.Get<ISettings>().Change(SampleSettings.GpuProcess, "in-process").Should().BeOfType<Ok<SettingValue>>().Which.Value.PendingText.Should().BeNull("the saved value is the one it started with");
    }

    [Fact]
    public void Change_ChecksTheValueOnce_AndReturnsTheRefusal_WritingNothing()
    {
        using var bed = SettingsTestBed.Begin();

        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "0").Should().Be(new Refused<SettingValue>("'0' is not a valid value for sample.checkIntervalHours; use a whole number of hours from 1 to 720"));
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse();
    }

    [Fact]
    public void ARunSetting_HasNoWritableProvider_SoChangeAndResetRefuseIt()
    {
        using var bed = SettingsTestBed.Begin();
        const string Refusal = "sample.record cannot be saved: no writable settings provider holds it.";

        ServiceLookup.Get<ISettings>().Change(SampleSettings.Record, "run.mp4").Should().Be(new Refused<SettingValue>(Refusal));
        ServiceLookup.Get<ISettings>().Reset(SampleSettings.Record).Should().Be(new Refused<SettingValue>(Refusal));
    }

    [Fact]
    public void AnUnregisteredSetting_FailsWhenRead()
    {
        using var bed = SettingsTestBed.Begin();
        var unregistered = SampleSettings.Enabled with { };
        Setting<bool> other = Flag("sample.unregistered", "Never registered.");

        ServiceLookup.Get<ISettings>().Read(unregistered).Should().BeTrue("an equal setting is the registered one");
        FluentActions.Invoking(() => ServiceLookup.Get<ISettings>().Read(other)).Should().Throw<InvalidOperationException>()
            .WithMessage("sample.unregistered is not a registered setting*");
    }

    [Fact]
    public void Listeners_HearASavedChange_ButNotARestartSetting_OrOneAHigherProviderOverrides()
    {
        using var bed = SettingsTestBed.Begin();
        var heard = new List<string>();
        bed.Layer.Add(SettingsListenerStub.Create(heard));

        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "12");
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "12");
        ServiceLookup.Get<ISettings>().Change(SampleSettings.GpuProcess, "in-process");
        bed.Layer.Settings(s => s.Override(SampleSettings.Channel, "internal"));
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Channel, "pre-release");
        ServiceLookup.Get<ISettings>().Reset(SampleSettings.Interval);

        heard.Should().Equal("sample.checkIntervalHours", "sample.channel", "sample.checkIntervalHours");
    }

    [Fact]
    public void Listeners_HearNothing_WhenAChangeOrResetLeavesTheReadValueAsItWas()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.checkIntervalHours: 6\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(SampleSettings.Interval.Default);
        var heard = new List<string>();
        bed.Layer.Add(SettingsListenerStub.Create(heard));

        ServiceLookup.Get<ISettings>().Reset(SampleSettings.Interval).Should().BeOfType<Ok<SettingValue>>();
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "6").Should().BeOfType<Ok<SettingValue>>();
        bed.Layer.Settings(s => s.Override(SampleSettings.Interval, TimeSpan.FromHours(6)));

        SettingsTestBed.Read().Should().Contain("\nsample.checkIntervalHours: 6\n", "the change was saved");
        heard.Should().BeEmpty("each value equals the shipped default code read before, so the read value never changed");
    }

    [Fact]
    public void Listeners_HearARestore_ForEachSettingWhoseReadValueChanges()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(
            "settings-history/000001-20261116T093000Z.yaml", "sample.checkIntervalHours: 12\nsample.channel: stable\n");
        SettingsTestBed.Write("sample.enabled: false\nsample.channel: internal\nsample.checkIntervalHours: 6\nsample.gpuProcess: in-process\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();
        bed.Layer.Settings(s => s.Override(SampleSettings.Channel, "pre-release"));
        var heard = new List<string>();
        bed.Layer.Add(SettingsListenerStub.Create(heard));
        int number = ServiceLookup.Get<ISettings>().Versions(File)
            .Single(version => string.Equals(version.Values.GetValueOrDefault("sample.checkIntervalHours"), "12", StringComparison.Ordinal)).Number;

        ServiceLookup.Get<ISettings>().Restore(File, number).Should().BeOfType<Ok<SettingsVersion>>();

        heard.Should().BeEquivalentTo(
            ["sample.enabled", "sample.checkIntervalHours"],
            "sample.channel is overridden by the test provider and sample.gpuProcess waits for the restart");
    }

    [Fact]
    public void AListenerBelow_HearsAChangeMadeOnTheLayerAbove_AndALayersListenerIsGoneWhenItEnds()
    {
        using var bed = SettingsTestBed.Begin();
        var below = new List<string>();
        var above = new List<string>();
        bed.Layer.Add(SettingsListenerStub.Create(below));

        using (TestLayer inner = TestLookup.Begin(Unfaked.Production))
        {
            inner.Add(SettingsListenerStub.Create(above));
            ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "12");
        }

        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "24");

        below.Should().Equal("sample.checkIntervalHours", "sample.checkIntervalHours");
        above.Should().Equal("sample.checkIntervalHours");
    }

    [Fact]
    public void AProviderReportingANameThatIsNotASetting_IsAnErrorNamingBoth()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Layer.Add(SettingsProviderStub.Create("stub", out Action<string[]> report));

        FluentActions.Invoking(() => report(["sample.recrod"])).Should().Throw<InvalidOperationException>()
            .WithMessage("stub reported a change to 'sample.recrod', which is not a setting.");
    }

    [Fact]
    public void TwoProvidersWithOneId_OrTwoSettingsWithOneName_StopTheStart()
    {
        using (TestLayer t = TestLookup.Begin(Unfaked.Production))
        {
            t.Add(SettingsProviderStub.Create("shipped"));

            FluentActions.Invoking(() => ServiceLookup.Get<ISettings>()).Should().Throw<ServiceRegistrationException>()
                .WithMessage("*Two settings providers have the id shipped: ShippedSettingsProvider and SettingsProviderStub.*");
        }

        using TestLayer twice = TestLookup.Begin(Unfaked.Production);
        twice.Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Enabled, Flag("sample.enabled", "Another.")));
        FluentActions.Invoking(() => ServiceLookup.Get<ISettingsCatalog>()).Should().Throw<ServiceRegistrationException>()
            .WithMessage("*Two settings are registered with the name sample.enabled: \"Whether the sample runs.\" and \"Another.\".*");
    }

    [Fact]
    public void TheSameSettingDeclaredTwice_IsOneSetting()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Enabled));
        t.Add<ISettingDeclarations>(new TestSettingDeclarations(SampleSettings.Enabled));

        ServiceLookup.Get<ISettingsCatalog>().All.Count(s => string.Equals(s.Name, SampleSettings.Enabled.Name, StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public void ASettingsFileThatCannotBeRead_PassesThrough_SaysSoOnce_AndRefusesAChange()
    {
        using var bed = SettingsTestBed.Begin(prepare: t => t.SimulateFileSystem().SimulateUserDataFolder(new UserDataFolder(UnsetVariable, "Denice")));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable");

        bed.Console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle()
            .Which.Should().StartWith("Denice cannot read its settings, so every setting has its shipped value:")
            .And.Contain(UnsetVariable);
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Channel, "internal").Should().BeOfType<Refused<SettingValue>>().Which.Problem.Should()
            .StartWith("Denice cannot save settings:").And.Contain(UnsetVariable);
    }

    [Fact]
    public void EachFakeHome_HasItsOwnFile()
    {
        string home;
        using (var first = SettingsTestBed.Begin())
        {
            ServiceLookup.Get<ISettings>().Change(SampleSettings.Channel, "internal");
            home = first.Home;
        }

        using (SettingsTestBed.Begin())
        {
            ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable");
        }

        using var again = SettingsTestBed.Begin(home);
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");
    }

    private static Setting<bool> Flag(string name, string description) => new(
        name,
        description,
        true,
        _ => new Ok<bool>(true),
        _ => "true",
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);
}
