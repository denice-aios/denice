// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The last-known-good settings (pkg-d4e90c3ce176 broken-settings), moved with the settings.yaml code into
/// Denice.Settings and reached through <see cref="ISettings"/>: every successful load is saved once, the history keeps
/// the newest 20, a broken file is kept as <c>settings.yaml.broken</c> and replaced by the newest saved copy or by version
/// 0, and any version can be restored by number. All under a home that exists only in memory.
/// </summary>
public sealed class SettingsFileHistoryTests
{
    private const string Broken = "sample.enabled: false\nsample.channel: [stable]\n";

    private static readonly SettingsProviderId File = new("settings.yaml");

    [Fact]
    public void TheSettingsFile_IsTheOneProviderThatKeepsHistory()
    {
        using var bed = SettingsTestBed.Begin();

        ServiceLookup.Get<ISettings>().Versioned.Should().Equal(File);
    }

    [Fact]
    public void WithNoFile_NothingIsSaved_AndOnlyVersion0IsListed()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();

        SettingsTestBed.Copies().Should().BeEmpty();
        ServiceLookup.Get<ISettings>().Versions(File).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Number = 0, Saved = (DateTimeOffset?)null, Values = new Dictionary<string, string>(StringComparer.Ordinal) });
    }

    [Fact]
    public void ALoad_SavesTheFilesExactTextWithItsTime_Once()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.enabled: false\n");
        bed.Clock.Advance(TimeSpan.FromMinutes(5));

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel);
        ServiceLookup.Get<ISettings>().Versions(File);

        List<string> copies = SettingsTestBed.Copies();
        copies.Should().ContainSingle().Which.Should().EndWith("000001-20261116T093500Z.yaml");
        ServiceLookup.Get<IFileReader>().ReadAllText(copies[0]).Should().Be("sample.enabled: false\n");
        SettingsVersion newest = ServiceLookup.Get<ISettings>().Versions(File)[0];
        newest.Number.Should().Be(1);
        newest.Saved.Should().Be(SettingsTestBed.Start.AddMinutes(5));
        newest.Values.Should().Equal(new Dictionary<string, string>(StringComparer.Ordinal) { ["sample.enabled"] = "false" });
        SettingsFileProvider.Describe(newest).Should().Be("version 1 (saved 2026-11-16 09:35:00 UTC; sample.enabled: false)");
    }

    [Fact]
    public void ABrokenFile_IsRestoredToTheNewestSavedCopy_KeptAsBroken_AndReported()
    {
        using var bed = SettingsTestBed.Begin();
        string good = "sample.enabled: false\n";
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically("settings-history/000001-20261116T093000Z.yaml", good);
        SettingsTestBed.Write(Broken);

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();

        SettingsTestBed.Read().Should().Be(good);
        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.FilePath + ".broken").Should().Be(Broken);
        bed.Console.Error.TrimEnd().Should().Be(
            $"The settings file was broken: {SettingsTestBed.FilePath}, line 2: flow style ('[...]', '{{...}}') is not supported. "
            + "Denice restored settings version 1 (saved 2026-11-16 09:30:00 UTC; sample.enabled: false); "
            + $"the broken file is kept at {SettingsTestBed.FilePath}.broken.");
        SettingsTestBed.Copies().Should().ContainSingle("the restored text is already the newest copy");
    }

    [Fact]
    public void ABrokenFile_WithNoSavedCopy_IsRestoredToVersion0_AndReportedOnce()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write(Broken);

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable");

        SettingsTestBed.Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.FilePath + ".broken").Should().Be(Broken);
        bed.Console.Error.Should().Contain("Denice restored settings version 0 (the original; every default);");
        bed.Console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle();
    }

    [Fact]
    public void ALaterBreakage_ReplacesTheKeptBrokenFile()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically("settings.yaml.broken", Broken);
        const string Later = "sample.enabled: maybe\n";
        SettingsTestBed.Write(Later);

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();

        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.FilePath + ".broken").Should().Be(Later);
    }

    [Fact]
    public void SetAndReset_WorkAfterABreakage()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.channel: internal\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");
        SettingsTestBed.Write(Broken);

        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "12").Should().BeOfType<Ok<SettingValue>>();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));

        SettingsTestBed.Write(Broken);
        ServiceLookup.Get<ISettings>().Reset(SampleSettings.Channel).Should().BeOfType<Ok<SettingValue>>();
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable", "the reset returns it to its default");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));
        SettingsTestBed.Read().Should().EndWith("\nsample.checkIntervalHours: 12\n");
    }

    [Fact]
    public void ANameTheFileDoesNotHold_MakesItBroken()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.record: here.mp4\n");

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();

        bed.Console.Error.Should().Contain("'sample.record' is not a setting");
    }

    [Fact]
    public void SetAndReset_WriteTheFile_AndASavedCopyFollowsOnTheNextLoad()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Channel, "internal");
        ServiceLookup.Get<ISettings>().Change(SampleSettings.Interval, "12");
        ServiceLookup.Get<ISettings>().Reset(SampleSettings.Channel);

        SettingsTestBed.Read().Should().EndWith("\nsample.checkIntervalHours: 12\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));
        SettingsTestBed.Copies().Should().BeEmpty("the file was missing when it loaded; a changed file is saved when it next loads");
    }

    [Fact]
    public void Restore_OfASavedVersion_MakesItTheCurrentFile()
    {
        using var bed = SettingsTestBed.Begin();
        IUserDataFolder folder = ServiceLookup.Get<IUserDataFolder>();
        folder.WriteTextAtomically("settings-history/000001-20261116T093000Z.yaml", "sample.channel: stable\n");
        folder.WriteTextAtomically("settings-history/000002-20261116T093100Z.yaml", "sample.channel: pre-release\n");
        SettingsTestBed.Write("sample.channel: internal\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");

        SettingsVersion restored = ServiceLookup.Get<ISettings>().Restore(File, 3).Should().BeOfType<Ok<SettingsVersion>>().Which.Value;

        SettingsFileProvider.Describe(restored).Should().Be("version 3 (saved 2026-11-16 09:30:00 UTC; sample.channel: stable)");
        SettingsTestBed.Read().Should().Be("sample.channel: stable\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("stable");
        ServiceLookup.Get<ISettings>().Versions(File).Select(version => version.Values.GetValueOrDefault("sample.channel")).Should().Equal(
            "internal", "pre-release", "stable", null);
    }

    [Fact]
    public void Restore_OfVersion0_ReturnsEverySettingToItsDefault()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.enabled: false\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeFalse();

        ServiceLookup.Get<ISettings>().Restore(File, 0).Should().BeOfType<Ok<SettingsVersion>>().Which.Value.Number.Should().Be(0);

        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled).Should().BeTrue();
        ServiceLookup.Get<ISettings>().Versions(File)[0].Values.Should().ContainKey("sample.enabled", "the replaced settings can be restored in turn");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    public void Restore_OfAVersionThatDoesNotExist_IsRefusedAndWritesNothing(int number)
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.enabled: false\n");
        ServiceLookup.Get<ISettings>().Read(SampleSettings.Enabled);

        ServiceLookup.Get<ISettings>().Restore(File, number).Should().Be(new Refused<SettingsVersion>($"There is no settings version {number}; the versions are 0 to 1 (see 'denice settings history')."));
        SettingsTestBed.Read().Should().Be("sample.enabled: false\n");
    }

    [Fact]
    public void ASavedCopyThatNoLongerReads_IsNotOffered()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically("settings-history/000001-20261116T093000Z.yaml", Broken);

        ServiceLookup.Get<ISettings>().Versions(File).Should().ContainSingle().Which.Number.Should().Be(0);
    }

    [Fact]
    public void TheHistoryKeeps20Copies()
    {
        using var bed = SettingsTestBed.Begin();
        IUserDataFolder folder = ServiceLookup.Get<IUserDataFolder>();
        for (int sequence = 1; sequence <= 20; sequence++)
        {
            folder.WriteTextAtomically(
                $"settings-history/{sequence.ToString("D6", CultureInfo.InvariantCulture)}-20261116T093000Z.yaml",
                $"sample.checkIntervalHours: {sequence.ToString(CultureInfo.InvariantCulture)}\n");
        }

        SettingsTestBed.Write("sample.checkIntervalHours: 25\n");

        IReadOnlyList<SettingsVersion> versions = ServiceLookup.Get<ISettings>().Versions(File);

        SettingsTestBed.Copies().Should().HaveCount(20);
        SettingsTestBed.Copies()[0].Should().EndWith("000002-20261116T093000Z.yaml", "the oldest copy was dropped");
        versions.Select(version => version.Number).Should().Equal(Enumerable.Range(0, 21).Select(number => (number + 1) % 21));
        versions[0].Values["sample.checkIntervalHours"].Should().Be("25");
    }
}
