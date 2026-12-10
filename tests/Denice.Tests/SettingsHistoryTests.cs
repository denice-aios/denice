// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using SettingsVersion = Denice.Updates.SettingsVersion;

namespace Denice.Tests;

/// <summary>
/// The last-known-good settings (pkg-d4e90c3ce176 broken-settings), through <see cref="SettingsFile"/> on the real file
/// system under a temporary home (never the real user folder), with a fake clock and a recorded console: every
/// successful load is saved once, the history keeps the newest 20, a broken file is kept as <c>settings.yaml.broken</c>
/// and replaced by the newest saved copy or by version 0, and any version can be restored by number.
/// </summary>
public sealed class SettingsHistoryTests : IDisposable
{
    private const string Broken = "updates.enabled: false\nupdates.channel: [stable]\n";

    private static readonly DateTimeOffset Start = new(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider clock = new(Start);
    private readonly RecordingConsole console = new();
    private string? home;
    private SettingsFile settings = null!;

    private string HistoryFolder => Path.Combine(Path.GetDirectoryName(settings.FilePath)!, "settings-history");

    [Fact]
    public void WithNoFile_NothingIsSaved_AndOnlyVersion0IsListed()
    {
        using TestLayer t = Begin();
        settings.List();

        ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(HistoryFolder).Should().BeFalse();
        settings.History().Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Number = 0, Saved = (DateTimeOffset?)null, SavedDescription = "the original", SettingsDescription = "every default" });
    }

    [Fact]
    public void ASuccessfulLoad_SavesTheFilesExactTextWithItsTime()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");
        clock.Advance(TimeSpan.FromMinutes(5));

        settings.List();

        List<string> copies = Copies();
        copies.Should().ContainSingle().Which.Should().EndWith("000001-20261116T093500Z.yaml");
        ServiceLookup.Get<IFileReader>().ReadAllText(copies[0]).Should().Be(Read());
        settings.History()[0].Should().BeEquivalentTo(new
        {
            Number = 1,
            Saved = (DateTimeOffset?)Start.AddMinutes(5),
            SavedDescription = "saved 2026-11-16 09:35:00 UTC",
            SettingsDescription = "updates.enabled: false",
            Description = "version 1 (saved 2026-11-16 09:35:00 UTC; updates.enabled: false)",
        });
    }

    [Fact]
    public void AnUnchangedFile_IsNotSavedAgain()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");

        settings.List();
        settings.ReadBrowserDebugPort();
        new SettingsFile().List();
        settings.List();

        Copies().Should().ContainSingle();
    }

    [Fact]
    public void TheHistory_KeepsTheNewest20_DroppingTheOldest()
    {
        using TestLayer t = Begin();
        for (int hours = 1; hours <= 25; hours++)
        {
            settings.Set("updates.checkIntervalHours", hours.ToString(System.Globalization.CultureInfo.InvariantCulture));
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        IReadOnlyList<SettingsVersion> history = settings.History();

        Copies().Should().HaveCount(20);
        history.Select(version => version.Number).Should().Equal(Enumerable.Range(0, 21).Select(number => (number + 1) % 21));
        history[0].SettingsDescription.Should().Be("updates.checkIntervalHours: 25");
        history[19].SettingsDescription.Should().Be("updates.checkIntervalHours: 6");
        history[20].Number.Should().Be(SettingsVersion.Original);
    }

    [Fact]
    public void ABrokenFile_IsRestoredToTheNewestSavedCopy_KeptAsBroken_AndReported()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");
        settings.List();
        string good = Read();
        Write(Broken);

        string enabled = Value("updates.enabled");

        enabled.Should().Be("false");
        Read().Should().Be(good);
        ServiceLookup.Get<IFileReader>().ReadAllText(settings.BrokenFilePath).Should().Be(Broken);
        settings.BrokenFilePath.Should().Be(settings.FilePath + ".broken");
        console.Error.TrimEnd().Should().Be(
            $"The settings file was broken: {settings.FilePath}, line 2: flow style ('[...]', '{{...}}') is not supported. "
            + "Denice restored settings version 1 (saved 2026-11-16 09:30:00 UTC; updates.enabled: false); "
            + $"the broken file is kept at {settings.FilePath}.broken.");
        Copies().Should().ContainSingle("the restored text is already the newest copy");
    }

    [Fact]
    public void ABrokenFile_WithNoSavedCopy_IsRestoredToVersion0()
    {
        using TestLayer t = Begin();
        Write(Broken);

        settings.List().Should().OnlyContain(state => state.Value == state.DefaultValue);

        Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
        ServiceLookup.Get<IFileReader>().ReadAllText(settings.BrokenFilePath).Should().Be(Broken);
        console.Error.Should().Contain("Denice restored settings version 0 (the original; every default);");
    }

    [Fact]
    public void ABrokenFile_IsReportedOnce()
    {
        using TestLayer t = Begin();
        Write(Broken);

        settings.List();
        settings.List();

        console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle();
    }

    [Fact]
    public void ALaterBreakage_ReplacesTheKeptBrokenFile()
    {
        using TestLayer t = Begin();
        Write(Broken);
        settings.List();
        const string Later = "updates.enabled: maybe\n";
        Write(Later);

        settings.List();

        ServiceLookup.Get<IFileReader>().ReadAllText(settings.BrokenFilePath).Should().Be(Later);
    }

    [Fact]
    public void SetAndReset_WorkAfterABreakage()
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", "internal");
        settings.List();
        Write(Broken);

        settings.Set("updates.checkIntervalHours", "12");
        Value("updates.channel").Should().Be("internal");
        Value("updates.checkIntervalHours").Should().Be("12");

        Write(Broken);
        settings.Reset("updates.channel");
        Value("updates.channel").Should().Be("stable", "the reset returns it to its default");
        Value("updates.checkIntervalHours").Should().Be("12");
    }

    [Fact]
    public void Restore_OfASavedVersion_MakesItTheCurrentFile_AndSavesTheOneItReplaced()
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", "stable");
        clock.Advance(TimeSpan.FromMinutes(1));
        settings.Set("updates.channel", "pre-release");
        clock.Advance(TimeSpan.FromMinutes(1));
        string stable = ServiceLookup.Get<IFileReader>().ReadAllText(Copies()[^1]);

        SettingsVersion restored = settings.Restore(2);

        restored.Description.Should().Be("version 2 (saved 2026-11-16 09:31:00 UTC; updates.channel: stable)");
        Read().Should().Be(stable);
        settings.History().Select(version => version.SettingsDescription).Should().Equal(
            "updates.channel: stable", "updates.channel: pre-release", "updates.channel: stable", "every default");
    }

    [Fact]
    public void Restore_OfVersion0_ReturnsEverySettingToItsDefault()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");

        SettingsVersion restored = settings.Restore(0);

        restored.Number.Should().Be(0);
        settings.List().Should().OnlyContain(state => state.Value == state.DefaultValue);
        settings.History()[1].SettingsDescription.Should().Be("updates.enabled: false", "the replaced settings can be restored in turn");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    public void Restore_OfAVersionThatDoesNotExist_IsRefusedAndWritesNothing(int number)
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");
        string before = Read();

        Action act = () => settings.Restore(number);

        act.Should().Throw<InvalidSettingException>()
            .WithMessage($"There is no settings version {number}; the versions are 0 to 1 (see 'denice settings history').");
        Read().Should().Be(before);
    }

    [Fact]
    public void ASavedCopyThatNoLongerReads_IsNotOffered()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");
        settings.List();
        ServiceLookup.Get<IFileWriter>().WriteAllText(Copies()[0], Broken);
        ServiceLookup.Get<IFileWriter>().DeleteFile(settings.FilePath);

        settings.History().Should().ContainSingle().Which.Number.Should().Be(0);
    }

    public void Dispose()
    {
        if (home is not null)
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(home, recursive: true);
        }
    }

    // The test's layer: the real services, with the fake clock, the recorded console, and an environment whose home is a
    // fresh temporary folder, which is also the LOCALAPPDATA folder so the same test runs on Windows.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-settings-history-");
        t.Use<IEnvironment>(FakeEnvironment.Create(
                home: home,
                variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }))
            .Use<TimeProvider>(clock)
            .Use(console.Console);
        settings = new SettingsFile();
        return t;
    }

    // The saved copies' paths, oldest first.
    private List<string> Copies() =>
        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(HistoryFolder)
            .Select(child => child.FullPath)
            .Order(StringComparer.Ordinal)
            .ToList();

    // A setting's current value as the settings file lists it.
    private string Value(string name) =>
        settings.List().Single(state => string.Equals(state.Name, name, StringComparison.Ordinal)).Value;

    private string Read() => ServiceLookup.Get<IFileReader>().ReadAllText(settings.FilePath);

    private void Write(string text)
    {
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.GetDirectoryName(settings.FilePath)!);
        ServiceLookup.Get<IFileWriter>().WriteAllText(settings.FilePath, text);
    }
}
