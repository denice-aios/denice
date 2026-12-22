// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The Local provider's file behavior, through the real manager over the test's own storage (pkg-d4e90c3ce176
/// broken-settings): every save is atomic and a failed one changes neither the file nor the value read; a file that loads
/// is copied for recovery; a broken file is kept as <c>settings.yaml.broken</c> and replaced by the newest copy that still
/// reads, or by every default; and a file holding retired or moved names is kept in a dated backup and saved again at once
/// without them, keeping its other values, or, when that cannot be done, left exactly as it was.
/// </summary>
public sealed class SettingsFileRecoveryTests
{
    private const string Broken = "sample.enabled: false\nsample.channel: [stable]\n";
    private const string Backup = "settings.yaml.backup-20261116T093000Z";

    [Fact]
    public void WithNoFile_NothingIsSavedOrCopied()
    {
        using var bed = SettingsTestBed.Begin();

        bed.Settings.Read(SampleSettings.Enabled).Should().BeTrue();

        SettingsTestBed.Copies().Should().BeEmpty();
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse("reading never creates the file");
    }

    [Fact]
    public void ALoad_CopiesTheFilesExactTextWithItsTime_Once()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.enabled: false\n");
        bed.Clock.Advance(TimeSpan.FromMinutes(5));

        bed.Settings.Read(SampleSettings.Enabled).Should().BeFalse();
        bed.Settings.Read(SampleSettings.Channel);

        SettingsTestBed.Copies().Should().ContainSingle().Which.Should().EndWith("000001-20261116T093500Z.yaml");
        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.Copies()[0]).Should().Be("sample.enabled: false\n");
    }

    [Fact]
    public void ABrokenFile_IsRestoredToTheNewestSavedCopy_KeptAsBroken_AndReported()
    {
        using var bed = SettingsTestBed.Begin();
        string good = "sample.enabled: false\n";
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically("settings-history/000001-20261116T093000Z.yaml", good);
        SettingsTestBed.Write(Broken);

        bed.Settings.Read(SampleSettings.Enabled).Should().BeFalse();

        SettingsTestBed.Read().Should().Be(good);
        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.FilePath + ".broken").Should().Be(Broken);
        bed.Console.Error.TrimEnd().Should().Be(
            $"The settings file was broken: {SettingsTestBed.FilePath}, line 2: flow style ('[...]', '{{...}}') is not supported. "
            + "Denice restored settings version 1 (saved 2026-11-16 09:30:00 UTC; sample.enabled: false); "
            + $"the broken file is kept at {SettingsTestBed.FilePath}.broken.");
    }

    [Fact]
    public void ABrokenFile_WithNoCopyThatStillReads_IsRestoredToEveryDefault_AndReportedOnce()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically("settings-history/000001-20261116T093000Z.yaml", "sample.gone: 1\n");
        SettingsTestBed.Write(Broken);

        bed.Settings.Read(SampleSettings.Enabled).Should().BeTrue();
        bed.Settings.Read(SampleSettings.Channel).Should().Be("stable");

        SettingsTestBed.Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.FilePath + ".broken").Should().Be(Broken);
        bed.Console.Error.Should().Contain("Denice restored settings version 0 (the original; every default);");
        bed.Console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle();
    }

    [Fact]
    public void ABrokenFile_RestoredFromACopyWithRetiredNames_KeepsOnlyItsAcceptedValues()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(
            "settings-history/000001-20261116T093000Z.yaml", "updates.channel: internal\nsample.enabled: false\n");
        SettingsTestBed.Write(Broken);

        bed.Settings.Read(SampleSettings.Enabled).Should().BeFalse();

        SettingsTestBed.Read().Should().EndWith("\nsample.enabled: false\n").And.NotContain("updates.channel");
    }

    [Fact]
    public void ALaterBreakage_ReplacesTheKeptBrokenFile()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically("settings.yaml.broken", Broken);
        const string Later = "sample.enabled: maybe\n";
        SettingsTestBed.Write(Later);

        bed.Settings.Read(SampleSettings.Enabled).Should().BeTrue();

        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.FilePath + ".broken").Should().Be(Later);
    }

    [Fact]
    public void SetAndReset_WorkAfterTheFileBreaksOnDisk_AndKeepTheOtherValues()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.channel: internal\n");
        bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");
        SettingsTestBed.Write(Broken);

        bed.Manager.Change(SampleSettings.Interval, "12").Should().BeOfType<Ok<SettingValue>>();
        bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");
        bed.Settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));

        SettingsTestBed.Write(Broken);
        bed.Manager.Reset(SampleSettings.Channel).Should().BeOfType<Ok<SettingValue>>();
        bed.Settings.Read(SampleSettings.Channel).Should().Be("stable", "the reset removes its assignment, so the default answers");
        bed.Settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));
        SettingsTestBed.Read().Should().EndWith("\nsample.checkIntervalHours: 12\n").And.NotContain("sample.channel");
    }

    [Fact]
    public void SetAndReset_WriteTheFile_AndARecoveryCopyFollowsOnlyOnTheNextLoad()
    {
        string home;
        string saved;
        using (var bed = SettingsTestBed.Begin())
        {
            bed.Manager.Change(SampleSettings.Channel, "internal");
            bed.Manager.Change(SampleSettings.Interval, "12");
            bed.Manager.Reset(SampleSettings.Channel);

            saved = SettingsTestBed.Read();
            saved.Should().EndWith("\nsample.checkIntervalHours: 12\n").And.NotContain("sample.channel");
            bed.Settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));
            SettingsTestBed.Copies().Should().BeEmpty("the file was missing when it loaded; a saved file is copied when it next loads");
            home = bed.Home;
        }

        using var next = SettingsTestBed.Begin(home);
        next.Settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(12));
        SettingsTestBed.Copies().Should().ContainSingle();
        ServiceLookup.Get<IFileReader>().ReadAllText(SettingsTestBed.Copies()[0]).Should().Be(saved);
    }

    [Fact]
    public void TheRecoveryCopiesKeep20_DroppingTheOldest()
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

        bed.Settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(25));

        List<string> copies = SettingsTestBed.Copies();
        copies.Should().HaveCount(20);
        copies[0].Should().EndWith("000002-20261116T093000Z.yaml", "the oldest copy was dropped");
        ServiceLookup.Get<IFileReader>().ReadAllText(copies[^1]).Should().Be("sample.checkIntervalHours: 25\n");
    }

    [Fact]
    public void ANameTheFileDoesNotHold_MakesItBroken()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.record: here.mp4\n");

        bed.Settings.Read(SampleSettings.Enabled).Should().BeTrue();

        bed.Console.Error.Should().Contain("'sample.record' is not a setting");
    }

    [Fact]
    public void AFileWithRetiredNames_IsBackedUpThenSavedAtOnceWithoutThem_KeepingItsValues_AndReported()
    {
        using var bed = SettingsTestBed.Begin();
        const string Original = "# mine\nbrowser.profile: work\nsample.channel: internal\nupdates.checkIntervalHours: 12\nwebengine.gpuProcess: in-process\nsample.label: \"\"\n";
        SettingsTestBed.Write(Original);

        bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");

        string folder = Path.GetDirectoryName(SettingsTestBed.FilePath)!;
        ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(folder, Backup)).Should().Be(Original);
        SettingsTestBed.Read().Should().EndWith("\nsample.channel: internal\nsample.label: \"\"\n")
            .And.NotContain("browser.profile").And.NotContain("updates.").And.NotContain("webengine.");
        bed.Settings.Read(SampleSettings.Label).Should().BeEmpty();
        bed.Console.Error.TrimEnd().Should().Be(
            $"Denice removed settings it no longer keeps in {SettingsTestBed.FilePath}: browser.profile, updates.checkIntervalHours, webengine.gpuProcess. "
            + $"The original file is kept at {Path.Combine(folder, Backup)}.");
    }

    [Fact]
    public void ALaterLoadOfTheCleanedFile_NeedsNoMigration()
    {
        string home;
        using (var first = SettingsTestBed.Begin())
        {
            SettingsTestBed.Write("updates.enabled: false\nsample.channel: internal\n");
            first.Settings.Read(SampleSettings.Channel).Should().Be("internal");
            home = first.Home;
        }

        using var again = SettingsTestBed.Begin(home);
        again.Settings.Read(SampleSettings.Channel).Should().Be("internal");

        again.Console.Error.Should().BeEmpty();
        SettingsTestBed.FolderNames().Should().ContainSingle(name => name.StartsWith("settings.yaml.backup-", StringComparison.Ordinal));
    }

    [Fact]
    public void ASecondMigrationAtTheSameTime_GetsItsOwnBackup()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(Backup, "earlier\n");
        SettingsTestBed.Write("recording.size: 1920x1080\n");

        bed.Settings.Read(SampleSettings.Enabled).Should().BeTrue();

        string folder = Path.GetDirectoryName(SettingsTestBed.FilePath)!;
        ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(folder, Backup)).Should().Be("earlier\n");
        ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(folder, Backup + "-1")).Should().Be("recording.size: 1920x1080\n");
    }

    [Fact]
    public void AMigrationWhoseBackupFails_LeavesTheOriginalIntact_ReportsIt_AndRefusesSaves()
    {
        IRandomGenerator random = FixedGuidFactory.Create();
        FileSystemOverlay? files = null;
        using var bed = SettingsTestBed.Begin(prepare: t =>
        {
            t.Use(random);
            files = t.SimulateFileSystem();
        });
        const string Original = "updates.enabled: false\nsample.channel: internal\n";
        SettingsTestBed.Write(Original);
        string backup = Path.Combine(Path.GetDirectoryName(SettingsTestBed.FilePath)!, Backup);
        files!.Handle(random.TemporarySiblingPath(backup), (operation, passThrough) => operation == FileSystemOperation.ReadAllBytes
            ? throw new IOException("The disk is full.")
            : passThrough());

        bed.Settings.Read(SampleSettings.Channel).Should().Be("stable", "a file that cannot be migrated is not read");

        SettingsTestBed.Read().Should().Be(Original);
        ServiceLookup.Get<IFileReader>().Exists(backup).Should().BeFalse();
        bed.Console.Error.Should().Contain($"{SettingsTestBed.FilePath} holds settings Denice no longer keeps there (updates.enabled), and its backup could not be written: The disk is full.");
        bed.Manager.Change(SampleSettings.Channel, "pre-release").Should().BeOfType<Refused<SettingValue>>()
            .Which.Problem.Should().StartWith("Denice cannot save settings:");
        SettingsTestBed.Read().Should().Be(Original);
    }

    [Fact]
    public void ASaveThatFailsBeforeTheReplace_IsRefused_KeepsTheOldFileAndValue_AndRemovesTheTemporaryFile()
    {
        IRandomGenerator random = FixedGuidFactory.Create();
        FileSystemOverlay? files = null;
        using var bed = SettingsTestBed.Begin(prepare: t =>
        {
            t.Use(random);
            files = t.SimulateFileSystem();
        });
        bed.Manager.Change(SampleSettings.Channel, "internal");
        string before = SettingsTestBed.Read();
        string temporary = random.TemporarySiblingPath(SettingsTestBed.FilePath);
        files!.Handle(temporary, (operation, passThrough) => operation == FileSystemOperation.ReadAllBytes
            ? throw new IOException("The disk is full.")
            : passThrough());

        bed.Manager.Change(SampleSettings.Channel, "pre-release").Should().Be(new Refused<SettingValue>("Denice cannot save settings: The disk is full."));

        ServiceLookup.Get<IFileReader>().Exists(temporary).Should().BeFalse();
        SettingsTestBed.Read().Should().Be(before);
        bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");
    }

    [Fact]
    public void Change_LeavesOnlyTheSettingsFileInItsFolder()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Manager.Change(SampleSettings.Channel, "internal");
        bed.Manager.Change(SampleSettings.Channel, "pre-release");

        SettingsTestBed.FolderNames().Should().Equal("settings.yaml");
    }

    [Fact]
    public void ASettingsFileThatCannotBeRead_IsUnassigned_SaysSoOnce_AndRefusesAChange()
    {
        const string UnsetVariable = "DENICE_TEST_FOLDER_THAT_IS_NEVER_SET";
        using var bed = SettingsTestBed.Begin(prepare: t => t.SimulateFileSystem().SimulateUserDataFolder(new UserDataFolder(UnsetVariable, "Denice")));

        bed.Settings.Read(SampleSettings.Enabled).Should().BeTrue();
        bed.Settings.Read(SampleSettings.Channel).Should().Be("stable");

        bed.Console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle()
            .Which.Should().StartWith("Denice cannot read its settings, so every setting has its shipped value:")
            .And.Contain(UnsetVariable);
        bed.Manager.Change(SampleSettings.Channel, "internal").Should().BeOfType<Refused<SettingValue>>().Which.Problem.Should()
            .StartWith("Denice cannot save settings:").And.Contain(UnsetVariable);
    }

    [Fact]
    public void EachFakeHome_HasItsOwnFile()
    {
        string home;
        using (var first = SettingsTestBed.Begin())
        {
            first.Manager.Change(SampleSettings.Channel, "internal");
            home = first.Home;
        }

        using (var other = SettingsTestBed.Begin())
        {
            other.Settings.Read(SampleSettings.Channel).Should().Be("stable");
        }

        using var again = SettingsTestBed.Begin(home);
        again.Settings.Read(SampleSettings.Channel).Should().Be("internal");
    }
}
