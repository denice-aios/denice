// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The per-user <c>settings.yaml</c> through <see cref="SettingsFile"/> and the typed <see cref="UpdateSettings"/>, on
/// the real file system under a temporary home (never the real user folder): defaults with no file, validated changes,
/// resets, and a replace-in-one-step write that never leaves a temporary file behind. A broken file and the history of
/// settings that loaded are covered by <see cref="SettingsHistoryTests"/>.
/// </summary>
public sealed class SettingsFileTests : IDisposable
{
    private const string ChannelDefault = "pre-release while no stable release exists, then stable";

    private static readonly UpdateSettings Defaults = new(true, UpdateChannel.PreReleaseUntilStable, TimeSpan.FromHours(6));

    private string? home;
    private SettingsFile settings = null!;

    [Fact]
    public void FilePath_IsSettingsYamlInsideTheTemporaryHome()
    {
        using TestLayer t = Begin();
        settings.FilePath.Should().StartWith(home);
        Path.GetFileName(settings.FilePath).Should().Be("settings.yaml");
    }

    [Fact]
    public void WithNoFile_EverySettingHasItsDefault()
    {
        using TestLayer t = Begin();
        settings.List().Should().Equal(
            new SettingState("browser.debugPort", "0", "0"),
            new SettingState("browser.gpuCopyTimeoutSeconds", "10", "10"),
            new SettingState("webengine.gpuProcess", "own-process", "own-process"),
            new SettingState("browser.profile", "default", "default"),
            new SettingState("recording.size", "window", "window"),
            new SettingState("updates.enabled", "true", "true"),
            new SettingState("updates.channel", ChannelDefault, ChannelDefault),
            new SettingState("updates.checkIntervalHours", "6", "6"));
        settings.ReadUpdateSettings().Should().Be(Defaults);
        UpdateSettings.Read().Should().Be(Defaults);
        UpdateSettings.Defaults.Should().Be(Defaults);
        Exists(settings.FilePath).Should().BeFalse("listing never creates the file");
    }

    [Fact]
    public void BrowserDebugging_IsDisabledByDefaultAndControlledThroughSettings()
    {
        using TestLayer t = Begin();
        settings.ReadBrowserDebugPort().Should().Be(0);
        settings.Set("browser.debugPort", "9223");
        settings.ReadBrowserDebugPort().Should().Be(9223);
        settings.Reset("browser.debugPort");
        settings.ReadBrowserDebugPort().Should().Be(0);
    }

    [Theory]
    [InlineData("80")]
    [InlineData("65536")]
    [InlineData("-1")]
    public void BrowserDebugging_RejectsInvalidPorts(string port)
    {
        using TestLayer t = Begin();
        Action change = () => settings.Set("browser.debugPort", port);
        change.Should().Throw<InvalidSettingException>();
    }

    [Fact]
    public void WebEngineGpuProcess_IsOwnProcessByDefaultAndControlledThroughSettings()
    {
        using TestLayer t = Begin();
        settings.ReadWebEngineGpuOwnProcess().Should().Be(ShippedSettings.WebEngineGpuOwnProcess, "the tests that start the browser pass what ships");
        ShippedSettings.WebEngineGpuOwnProcess.Should().BeTrue();
        settings.Set("webengine.gpuProcess", "in-process");
        settings.ReadWebEngineGpuOwnProcess().Should().BeFalse();
        settings.Set("webengine.gpuProcess", "own-process");
        settings.ReadWebEngineGpuOwnProcess().Should().BeTrue();
        settings.Set("webengine.gpuProcess", "in-process");
        settings.Reset("webengine.gpuProcess");
        settings.ReadWebEngineGpuOwnProcess().Should().BeTrue();
    }

    [Theory]
    [InlineData("own")]
    [InlineData("Own-Process")]
    [InlineData("out-of-process")]
    [InlineData("")]
    public void WebEngineGpuProcess_RejectsAnythingButInProcessOrOwnProcess(string placement)
    {
        using TestLayer t = Begin();
        Action change = () => settings.Set("webengine.gpuProcess", placement);
        change.Should().Throw<InvalidSettingException>().WithMessage("*in-process or own-process*");
        settings.ReadWebEngineGpuOwnProcess().Should().BeTrue();
    }

    [Fact]
    public void BrowserGpuCopyTimeout_IsTenSecondsByDefaultAndControlledThroughSettings()
    {
        using TestLayer t = Begin();
        settings.ReadBrowserGpuCopyTimeout().Should().Be(TimeSpan.FromSeconds(10));
        settings.Set("browser.gpuCopyTimeoutSeconds", "1");
        settings.ReadBrowserGpuCopyTimeout().Should().Be(TimeSpan.FromSeconds(1));
        settings.Set("browser.gpuCopyTimeoutSeconds", "300");
        settings.ReadBrowserGpuCopyTimeout().Should().Be(TimeSpan.FromSeconds(300));
        settings.Reset("browser.gpuCopyTimeoutSeconds");
        settings.ReadBrowserGpuCopyTimeout().Should().Be(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("301")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("ten")]
    public void BrowserGpuCopyTimeout_RejectsValuesOutsideOneToThreeHundredSeconds(string seconds)
    {
        using TestLayer t = Begin();
        Action change = () => settings.Set("browser.gpuCopyTimeoutSeconds", seconds);
        change.Should().Throw<InvalidSettingException>();
    }

    [Fact]
    public void RecordingSize_FollowsTheWindowByDefaultAndIsFixedThroughSettings()
    {
        using TestLayer t = Begin();
        settings.ReadRecordingSize().Should().BeNull("window, the default, follows the window");
        settings.Set("recording.size", "1920x1080");
        settings.ReadRecordingSize().Should().Be(new Size(1920, 1080));
        settings.Set("recording.size", "320x240");
        settings.ReadRecordingSize().Should().Be(new Size(320, 240));
        settings.Set("recording.size", "3840x2160");
        settings.ReadRecordingSize().Should().Be(new Size(3840, 2160));
        settings.Set("recording.size", "window");
        settings.ReadRecordingSize().Should().BeNull();
        settings.Set("recording.size", "1280x720");
        settings.Reset("recording.size");
        settings.ReadRecordingSize().Should().BeNull();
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
        using TestLayer t = Begin();
        Action change = () => settings.Set("recording.size", size);

        change.Should().Throw<InvalidSettingException>()
            .WithMessage($"'{size}' is not a valid value for recording.size; use window, or <width>x<height> in even pixels from 320x240 to 3840x2160.");
        Exists(settings.FilePath).Should().BeFalse();
    }

    [Fact]
    public void BrowserProfile_SelectsDirectoryInsideTheSettingsFolder()
    {
        using TestLayer t = Begin();
        settings.Set("browser.profile", "clean-profile");
        settings.ReadBrowserCachePath().Should().Be(Path.Combine(Path.GetDirectoryName(settings.FilePath)!, "Browser", "clean-profile"));
        settings.Reset("browser.profile");
        settings.ReadBrowserCachePath().Should().Be(Path.Combine(Path.GetDirectoryName(settings.FilePath)!, "Browser", "default"));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("profile/child")]
    [InlineData("")]
    [InlineData("space name")]
    public void BrowserProfile_RejectsPathsAndInvalidNames(string profile)
    {
        using TestLayer t = Begin();
        Action change = () => settings.Set("browser.profile", profile);
        change.Should().Throw<InvalidSettingException>();
    }

    [Theory]
    [InlineData("browser.profile", "fresh-profile_2")]
    [InlineData("updates.enabled", "false")]
    [InlineData("updates.enabled", "true")]
    [InlineData("updates.channel", "stable")]
    [InlineData("updates.channel", "pre-release")]
    [InlineData("updates.checkIntervalHours", "1")]
    [InlineData("updates.checkIntervalHours", "720")]
    [InlineData("recording.size", "1920x1080")]
    [InlineData("recording.size", "window")]
    public void Set_OfAValidValue_IsListedAndWritten(string name, string value)
    {
        using TestLayer t = Begin();
        SettingState state = settings.Set(name, value);

        state.Name.Should().Be(name);
        state.Value.Should().Be(value);
        settings.List().Single(listed => string.Equals(listed.Name, name, StringComparison.Ordinal)).Value.Should().Be(value);
        Read().Should().Contain($"\n{name}: {value}\n");
    }

    [Fact]
    public void Set_ReachesTheTypedSettings()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");
        settings.Set("updates.channel", "stable");
        settings.Set("updates.checkIntervalHours", "24");

        UpdateSettings.Read().Should().Be(new UpdateSettings(false, UpdateChannel.Stable, TimeSpan.FromHours(24)));
    }

    [Theory]
    [InlineData("pre-release", UpdateChannel.PreRelease)]
    [InlineData("stable", UpdateChannel.Stable)]
    [InlineData("internal", UpdateChannel.Internal)]
    public void AChosenChannel_AlwaysWinsOverTheDefault(string value, UpdateChannel expected)
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", value);

        settings.ReadUpdateSettings().Channel.Should().Be(expected);
        settings.List().Single(state => string.Equals(state.Name, "updates.channel", StringComparison.Ordinal))
            .Should().Be(new SettingState("updates.channel", value, ChannelDefault));
    }

    [Fact]
    public void TheChannelDefault_IsNotAValueTheSettingAccepts()
    {
        using TestLayer t = Begin();
        Action act = () => settings.Set("updates.channel", ChannelDefault);

        act.Should().Throw<InvalidSettingException>();
    }

    [Theory]
    [InlineData("updates.enabled", "on", "true or false")]
    [InlineData("updates.channel", "nightly", "pre-release, internal or stable")]
    [InlineData("updates.checkIntervalHours", "0", "a whole number of hours from 1 to 720")]
    [InlineData("updates.checkIntervalHours", "721", "a whole number of hours from 1 to 720")]
    public void Set_OfAnInvalidValue_IsRefusedAndWritesNothing(string name, string value, string allowed)
    {
        using TestLayer t = Begin();
        Action act = () => settings.Set(name, value);

        act.Should().Throw<InvalidSettingException>()
            .WithMessage($"'{value}' is not a valid value for {name}; use {allowed}.");
        Exists(settings.FilePath).Should().BeFalse();
    }

    [Fact]
    public void Set_OfAnUnknownName_IsRefusedNamingTheSettings()
    {
        using TestLayer t = Begin();
        Action act = () => settings.Set("updates.colour", "red");

        act.Should().Throw<InvalidSettingException>().WithMessage("'updates.colour' is not a setting; the settings are *");
        Exists(settings.FilePath).Should().BeFalse();
    }

    [Fact]
    public void Reset_OfAnUnknownName_IsRefused()
    {
        using TestLayer t = Begin();
        Action act = () => settings.Reset("updates.colour");

        act.Should().Throw<InvalidSettingException>().WithMessage("'updates.colour' is not a setting*");
    }

    [Fact]
    public void Reset_ReturnsOneSettingToItsDefaultAndKeepsTheOthers()
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", "stable");
        settings.Set("updates.checkIntervalHours", "12");

        SettingState state = settings.Reset("updates.channel");

        state.Should().Be(new SettingState("updates.channel", ChannelDefault, ChannelDefault));
        settings.ReadUpdateSettings().Should().Be(Defaults with { CheckInterval = TimeSpan.FromHours(12) });
        Read().Should().NotContain("updates.channel:").And.Contain("\nupdates.checkIntervalHours: 12\n");
    }

    [Fact]
    public void Reset_OfEverySetting_LeavesOnlyComments()
    {
        using TestLayer t = Begin();
        settings.Set("updates.enabled", "false");

        settings.Reset("updates.enabled");

        Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
        settings.ReadUpdateSettings().Should().Be(Defaults);
    }

    [Fact]
    public void ASecondReader_SeesTheSameSettingsFromTheSameFile()
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", "stable");

        new SettingsFile().List().Single(state => string.Equals(state.Name, "updates.channel", StringComparison.Ordinal)).Value.Should().Be("stable");
    }

    [Fact]
    public void AHandWrittenFile_WithCommentsAndQuoting_IsRead()
    {
        using TestLayer t = Begin();
        Write("# mine\nupdates.enabled: 'false'  # off for now\n\nupdates.checkIntervalHours: \"48\"\n");

        settings.ReadUpdateSettings().Should().Be(Defaults with { Enabled = false, CheckInterval = TimeSpan.FromHours(48) });
    }

    [Fact]
    public void Write_LeavesOnlyTheSettingsFileAndItsHistoryInItsFolder()
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", "stable");
        settings.Set("updates.channel", "pre-release");

        string folder = Path.GetDirectoryName(settings.FilePath)!;
        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(folder)
            .Select(child => Path.GetFileName(child.FullPath))
            .Should().BeEquivalentTo("settings.yaml", "settings-history");
        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(Path.Combine(folder, "settings-history"))
            .Should().ContainSingle().Which.FullPath.Should().EndWith(".yaml");
    }

    [Fact]
    public void Write_ThatFailsBeforeTheReplace_KeepsTheOldFileAndRemovesTheTemporaryFile()
    {
        using TestLayer t = Begin();
        settings.Set("updates.channel", "stable");
        string before = Read();
        IRandomGenerator random = FixedGuidFactory.Create();
        string temporary = random.TemporarySiblingPath(settings.FilePath);
        using TestLayer failing = TestLookup.Begin(Unfaked.Production).Use(random);
        failing.SimulateFileSystem().Handle(temporary, (operation, passThrough) => operation == FileSystemOperation.ReadAllBytes
            ? throw new IOException("The disk is full.")
            : passThrough());
        var failingSettings = new SettingsFile();

        Action act = () => failingSettings.Set("updates.channel", "pre-release");

        act.Should().Throw<IOException>().WithMessage("The disk is full.");
        ServiceLookup.Get<IFileReader>().Exists(temporary).Should().BeFalse();
        ServiceLookup.Get<IFileReader>().ReadAllText(settings.FilePath).Should().Be(before);
    }

    public void Dispose()
    {
        if (home is not null)
        {
            ServiceLookup.Process.Production<IDirectoryWriter>().DeleteDirectory(home, recursive: true);
        }
    }

    // A fake environment whose home is the temporary folder; LOCALAPPDATA points there too, so the per-user folder is
    // inside it on every OS.
    private static IEnvironment TemporaryHome(string root) =>
        FakeEnvironment.Create(
            home: root,
            variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = root });

    private static bool Exists(string path) => ServiceLookup.Get<IFileReader>().Exists(path);

    // The test's layer: the real services, with an environment whose home is a fresh temporary folder.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-settings-");
        t.Use(TemporaryHome(home));
        settings = new SettingsFile();
        return t;
    }

    private string Read() => ServiceLookup.Get<IFileReader>().ReadAllText(settings.FilePath);

    private void Write(string text)
    {
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.GetDirectoryName(settings.FilePath)!);
        ServiceLookup.Get<IFileWriter>().WriteAllText(settings.FilePath, text);
    }
}
