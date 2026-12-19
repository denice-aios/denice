// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The settings production registers (the desktop's browser.*, webengine.gpuProcess and recording.size; Updates'
/// updates.*), found by name in the catalog and reached through <see cref="ISettings"/> over production's providers, under
/// a home that exists only in memory: their defaults with no file, the values each accepts and refuses, a value read from
/// the file, and a change written to it and listed. Moved from the old SettingsFileTests (Denice.Updates' SettingsFile).
/// </summary>
public sealed class RegisteredSettingsTests
{
    private static readonly SettingsProviderId Shipped = new("shipped");
    private static readonly SettingsProviderId File = new("settings.yaml");

    [Fact]
    public void WithNoFile_EverySettingHasItsDefault()
    {
        using var bed = SettingsTestBed.Begin();

        new[]
        {
            ("browser.debugPort", "0"),
            ("browser.gpuCopyTimeoutSeconds", "10"),
            ("webengine.gpuProcess", "own-process"),
            ("browser.profile", "default"),
            ("recording.size", "window"),
            ("updates.enabled", "true"),
            ("updates.channel", "stable"),
            ("updates.checkIntervalHours", "6"),
        }.Should().AllSatisfy(expected =>
        {
            SettingValue value = ServiceLookup.Get<ISettings>().Describe(Find(expected.Item1));
            value.Text.Should().Be(expected.Item2, expected.Item1);
            value.From.Should().Be(Shipped, expected.Item1);
        });
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse("reading never creates the file");
    }

    [Fact]
    public void BrowserDebugging_IsDisabledByDefaultAndControlledThroughSettings()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("browser.debugPort: 9223\n");

        ServiceLookup.Get<ISettings>().Read(Find<int>("browser.debugPort")).Should().Be(9223);
        Find<int>("browser.debugPort").Default.Should().Be(0);
        Find<int>("browser.debugPort").Parse("1024").Should().Be(new Ok<int>(1024));
        Find<int>("browser.debugPort").Parse("65535").Should().Be(new Ok<int>(65535));
    }

    [Theory]
    [InlineData("80")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("09223")]
    [InlineData("00")]
    public void BrowserDebugging_RejectsInvalidPorts(string port)
    {
        using var bed = SettingsTestBed.Begin();

        RefusesWritingNothing("browser.debugPort", port, "0 to disable, or a port from 1024 to 65535");
    }

    [Fact]
    public void WebEngineGpuProcess_IsOwnProcessByDefaultAndControlledThroughSettings()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("webengine.gpuProcess: in-process\n");

        ServiceLookup.Get<ISettings>().Describe(Find("webengine.gpuProcess")).Text.Should().Be("in-process");
        Find("webengine.gpuProcess").DefaultText.Should().Be("own-process");
        Find("webengine.gpuProcess").Problem("own-process").Should().BeNull();
    }

    [Theory]
    [InlineData("own")]
    [InlineData("Own-Process")]
    [InlineData("out-of-process")]
    [InlineData("")]
    public void WebEngineGpuProcess_RejectsAnythingButInProcessOrOwnProcess(string placement)
    {
        using var bed = SettingsTestBed.Begin();

        RefusesWritingNothing("webengine.gpuProcess", placement, "in-process or own-process");
        ServiceLookup.Get<ISettings>().Describe(Find("webengine.gpuProcess")).Text.Should().Be("own-process");
    }

    [Fact]
    public void BrowserGpuCopyTimeout_IsTenSecondsByDefaultAndControlledThroughSettings()
    {
        using var bed = SettingsTestBed.Begin();
        Setting<TimeSpan> timeout = Find<TimeSpan>("browser.gpuCopyTimeoutSeconds");
        ServiceLookup.Get<ISettings>().Read(timeout).Should().Be(TimeSpan.FromSeconds(10));

        ServiceLookup.Get<ISettings>().Change(timeout, "1").Should().BeOfType<Ok<SettingValue>>();
        ServiceLookup.Get<ISettings>().Read(timeout).Should().Be(TimeSpan.FromSeconds(1));
        ServiceLookup.Get<ISettings>().Change(timeout, "300").Should().BeOfType<Ok<SettingValue>>();
        ServiceLookup.Get<ISettings>().Read(timeout).Should().Be(TimeSpan.FromSeconds(300));
        ServiceLookup.Get<ISettings>().Reset(timeout).Should().BeOfType<Ok<SettingValue>>();
        ServiceLookup.Get<ISettings>().Read(timeout).Should().Be(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("301")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("ten")]
    [InlineData("010")] // a leading zero: a YAML 1.1 reader takes it as octal (8)
    public void BrowserGpuCopyTimeout_RejectsValuesOutsideOneToThreeHundredSeconds(string seconds)
    {
        using var bed = SettingsTestBed.Begin();

        RefusesWritingNothing("browser.gpuCopyTimeoutSeconds", seconds, "a whole number of seconds from 1 to 300");
    }

    [Fact]
    public void RecordingSize_FollowsTheWindowByDefaultAndIsFixedThroughSettings()
    {
        using var bed = SettingsTestBed.Begin();
        Setting<Size?> size = Find<Size?>("recording.size");
        SettingsTestBed.Write("recording.size: 1920x1080\n");

        ServiceLookup.Get<ISettings>().Read(size).Should().Be(new Size(1920, 1080));
        size.Default.Should().BeNull("window, the default, follows the window");
        size.Parse("320x240").Should().Be(new Ok<Size?>(new Size(320, 240)));
        size.Parse("3840x2160").Should().Be(new Ok<Size?>(new Size(3840, 2160)));
        size.Parse("window").Should().Be(new Ok<Size?>(null));
    }

    [Theory]
    [InlineData("1921x1080")]
    [InlineData("1920x1081")]
    [InlineData("318x240")]
    [InlineData("320x238")]
    [InlineData("3842x2160")]
    [InlineData("3840x2162")]
    [InlineData("01920x1080")]
    [InlineData("1920x01080")]
    [InlineData("1920X1080")]
    [InlineData("1920x")]
    [InlineData("x1080")]
    [InlineData("1920")]
    [InlineData("-1920x1080")]
    [InlineData("+1920x1080")]
    [InlineData("1920x1080x2")]
    [InlineData("1920 x 1080")]
    [InlineData("Window")]
    [InlineData("")]
    public void RecordingSize_RejectsOddUnboundedOrMalformedSizes(string size)
    {
        using var bed = SettingsTestBed.Begin();

        RefusesWritingNothing("recording.size", size, "window, or <width>x<height> in even pixels from 320x240 to 3840x2160");
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("profile/child")]
    [InlineData("")]
    [InlineData("space name")]
    public void BrowserProfile_RejectsPathsAndInvalidNames(string profile)
    {
        using var bed = SettingsTestBed.Begin();

        RefusesWritingNothing("browser.profile", profile, "1 to 64 letters, digits, underscores, or hyphens");
    }

    [Theory]
    [InlineData("browser.profile", "fresh-profile_2")]
    [InlineData("updates.enabled", "false")]
    [InlineData("updates.enabled", "true")]
    [InlineData("updates.channel", "stable")]
    [InlineData("updates.channel", "pre-release")]
    [InlineData("updates.channel", "internal")]
    [InlineData("updates.checkIntervalHours", "1")]
    [InlineData("updates.checkIntervalHours", "720")]
    [InlineData("recording.size", "1920x1080")]
    [InlineData("recording.size", "window")]
    public void Change_OfAValidValue_IsWrittenAndDescribed(string name, string value)
    {
        using var bed = SettingsTestBed.Begin();
        Setting setting = Find(name);

        SettingValue changed = ServiceLookup.Get<ISettings>().Change(setting, value).Should().BeOfType<Ok<SettingValue>>().Which.Value;

        changed.WritesTo.Should().Be(File);
        (setting.TakesEffect == SettingTakesEffect.Immediately ? changed.Text : changed.PendingText ?? changed.Text).Should().Be(value);
        SettingsTestBed.Read().Should().Contain($"\n{name}: {value}\n");
    }

    [Fact]
    public void AHandWrittenFile_WithCommentsAndQuoting_IsRead()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("# mine\nupdates.enabled: 'false'  # off for now\n\nupdates.checkIntervalHours: \"48\"\n");

        ServiceLookup.Get<ISettings>().Read(Find<bool>("updates.enabled")).Should().BeFalse();
        ServiceLookup.Get<ISettings>().Describe(Find("updates.checkIntervalHours")).Text.Should().Be("48");
    }

    [Fact]
    public void Reset_ReturnsOneSettingToItsDefaultAndKeepsTheOthers()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Change(Find("updates.channel"), "internal");
        ServiceLookup.Get<ISettings>().Change(Find("updates.checkIntervalHours"), "12");

        SettingValue reset = ServiceLookup.Get<ISettings>().Reset(Find("updates.channel")).Should().BeOfType<Ok<SettingValue>>().Which.Value;

        reset.Text.Should().Be("stable");
        reset.From.Should().Be(Shipped);
        ServiceLookup.Get<ISettings>().Describe(Find("updates.checkIntervalHours")).Text.Should().Be("12");
        SettingsTestBed.Read().Should().NotContain("updates.channel:").And.Contain("\nupdates.checkIntervalHours: 12\n");
    }

    [Fact]
    public void Reset_OfEverySetting_LeavesOnlyComments()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Change(Find("updates.enabled"), "false");

        ServiceLookup.Get<ISettings>().Reset(Find("updates.enabled"));

        SettingsTestBed.Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
        ServiceLookup.Get<ISettings>().Describe(Find("updates.enabled")).From.Should().Be(Shipped);
    }

    [Fact]
    public void Change_LeavesOnlyTheSettingsFileInItsFolder()
    {
        using var bed = SettingsTestBed.Begin();
        ServiceLookup.Get<ISettings>().Change(Find("updates.channel"), "internal");
        ServiceLookup.Get<ISettings>().Change(Find("updates.channel"), "pre-release");

        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(Path.GetDirectoryName(SettingsTestBed.FilePath)!)
            .Select(child => Path.GetFileName(child.FullPath))
            .Should().Equal("settings.yaml");
    }

    [Fact]
    public void Change_ThatFailsBeforeTheReplace_KeepsTheOldFileAndRemovesTheTemporaryFile()
    {
        IRandomGenerator random = FixedGuidFactory.Create();
        FileSystemOverlay? files = null;
        using var bed = SettingsTestBed.Begin(prepare: t =>
        {
            t.Use(random);
            files = t.SimulateFileSystem();
        });
        ServiceLookup.Get<ISettings>().Change(Find("updates.channel"), "internal");
        string before = SettingsTestBed.Read();
        string temporary = random.TemporarySiblingPath(SettingsTestBed.FilePath);
        files!.Handle(temporary, (operation, passThrough) => operation == FileSystemOperation.ReadAllBytes
            ? throw new IOException("The disk is full.")
            : passThrough());

        Action change = () => ServiceLookup.Get<ISettings>().Change(Find("updates.channel"), "pre-release");

        change.Should().Throw<IOException>().WithMessage("The disk is full.");
        ServiceLookup.Get<IFileReader>().Exists(temporary).Should().BeFalse();
        SettingsTestBed.Read().Should().Be(before);
    }

    // A registered setting, found by name.
    private static Setting Find(string name) =>
        ServiceLookup.Get<ISettingsCatalog>().Find(name).Should().NotBeNull($"{name} is registered").And.Subject.As<Setting>();

    // A registered setting of a known value type, found by name.
    private static Setting<T> Find<T>(string name) => Find(name).Should().BeOfType<Setting<T>>().Subject;

    // A value the setting refuses: the refusal names it and what it accepts, and nothing is written.
    private static void RefusesWritingNothing(string name, string text, string allowed)
    {
        ServiceLookup.Get<ISettings>().Change(Find(name), text)
            .Should().Be(new Refused<SettingValue>($"'{text}' is not a valid value for {name}; use {allowed}"));
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse();
    }
}
