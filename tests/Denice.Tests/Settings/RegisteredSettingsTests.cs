// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The settings production declares (the desktop's browser.debugPort and recording.size, the run inputs
/// recording.outputPath and run.diagnosticsScript, and Updates' updates.enabled and updates.channel), each with exactly one
/// storage category, found by name and reached through the real manager over the Local provider and Default, under a home
/// that exists only in memory: their declarations, the values each accepts and refuses, a value read from the file, and a
/// change written to it, or refused when the setting has no Local storage.
/// </summary>
public sealed class RegisteredSettingsTests
{
    private static readonly SettingsProviderId Shipped = new("shipped");
    private static readonly SettingsProviderId File = new("settings.yaml");
    private static readonly string[] RetiredNames = ["browser.profile", "browser.gpuCopyTimeoutSeconds", "webengine.gpuProcess", "updates.checkIntervalHours", "run.record", "run.duration"];

    [Fact]
    public void EveryProductionSetting_IsDeclaredOnce_WithItsStorageCliTimingAndDefault()
    {
        using var bed = SettingsTestBed.Begin();

        new[]
        {
            ("browser.debugPort", SettingStorage.Local, SettingTiming.AtStartup, (object?)0, false),
            ("recording.size", SettingStorage.None, SettingTiming.AtStartup, null, true),
            ("recording.outputPath", SettingStorage.None, SettingTiming.AtStartup, null, true),
            ("run.diagnosticsScript", SettingStorage.None, SettingTiming.AtStartup, null, true),
            ("updates.enabled", SettingStorage.None, SettingTiming.Immediate, true, false),
            ("updates.channel", SettingStorage.Server, SettingTiming.Immediate, UpdateChannel.Stable, false),
        }.Should().AllSatisfy(expected =>
        {
            Setting setting = Find(expected.Item1);
            setting.Storage.Should().Be(expected.Item2, expected.Item1);
            setting.Timing.Should().Be(expected.Item3, expected.Item1);
            setting.DefaultValue.Should().Be(expected.Item4, expected.Item1);
            setting.AllowsNull.Should().Be(expected.Item5, expected.Item1);
            setting.AllowCLI.Should().BeTrue(expected.Item1);
            bed.Manager.Describe(setting).Should().Be(new SettingValue(setting, expected.Item4, Shipped, setting.Storage == SettingStorage.Local ? File : null, null));
        });
        RetiredNames.Should().AllSatisfy(retired => bed.Settings.Find(retired).Should().BeNull(retired));
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse("reading never creates the file");
    }

    [Fact]
    public void BrowserDebugging_IsDisabledByDefaultAndControlledThroughSettings()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("browser.debugPort: 9223\n");

        bed.Settings.Read(Find<int>("browser.debugPort")).Should().Be(9223);
        Find<int>("browser.debugPort").DefaultValue.Should().Be(0);
        Find<int>("browser.debugPort").Parse("1024").Should().Be(new Ok<object?>(1024));
        Find<int>("browser.debugPort").Parse("65535").Should().Be(new Ok<object?>(65535));
        bed.Manager.Change(Find("browser.debugPort"), "9222").Should().BeOfType<Ok<SettingValue>>();
        SettingsTestBed.Read().Should().EndWith("\nbrowser.debugPort: 9222\n");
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
    public void RecordingSize_FollowsTheWindowByDefault_AndIsFixedForARun()
    {
        using var bed = SettingsTestBed.Begin();
        Setting<Size?> size = Find<Size?>("recording.size");
        SettingInputs.AttachCommandLine([new SettingInput("recording.size", "1920x1080", "--recording.size")]).Should().BeEmpty();

        bed.Settings.Read(size).Should().Be(new Size(1920, 1080));
        size.DefaultValue.Should().BeNull("window, the default, follows the window");
        size.Parse("320x240").Should().Be(new Ok<object?>(new Size(320, 240)));
        size.Parse("3840x2160").Should().Be(new Ok<object?>(new Size(3840, 2160)));
        size.Parse("window").Should().Be(new Ok<object?>(null));
        size.Parse(null).Should().Be(new Ok<object?>(null));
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
    [InlineData("updates.enabled", "false", "updates.enabled cannot be saved: it has no persistent storage")]
    [InlineData("updates.channel", "internal", "updates.channel cannot be saved: its Server storage is not available")]
    [InlineData("recording.size", "1920x1080", "recording.size cannot be saved: it has no persistent storage")]
    [InlineData("recording.outputPath", "out.mp4", "recording.outputPath cannot be saved: it has no persistent storage")]
    [InlineData("run.diagnosticsScript", "run.yaml", "run.diagnosticsScript cannot be saved: it has no persistent storage")]
    public void ASettingWithNoLocalStorage_IsRefusedASave_AndNothingIsWritten(string name, string value, string refusal)
    {
        using var bed = SettingsTestBed.Begin();

        bed.Manager.Change(Find(name), value).Should().Be(new Refused<SettingValue>(refusal));
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse();
    }

    [Theory]
    [InlineData("stable", UpdateChannel.Stable)]
    [InlineData("pre-release", UpdateChannel.PreRelease)]
    [InlineData("internal", UpdateChannel.Internal)]
    public void UpdatesChannel_TakesEverySupportedChannel_FromTheCommandLine(string text, UpdateChannel channel)
    {
        using var bed = SettingsTestBed.Begin();

        SettingInputs.AttachCommandLine([new SettingInput("updates.channel", text, "--updates.channel")]).Should().BeEmpty();

        bed.Settings.Read(Find<UpdateChannel>("updates.channel")).Should().Be(channel);
    }

    [Fact]
    public void RecordingOutputPath_IsOffByDefault_AndAnEmptyPathIsOff()
    {
        Setting<string?> output = Find<string?>("recording.outputPath");

        output.DefaultValue.Should().BeNull();
        output.Parse(string.Empty).Should().Be(new Ok<object?>(null));
        output.Parse("run.mp4").Should().Be(new Ok<object?>("run.mp4"));
    }

    // A declared setting, found by name.
    private static Setting Find(string name) =>
        SettingsTestBed.Declarations.SingleOrDefault(setting => string.Equals(setting.Name, name, StringComparison.Ordinal)).Should().NotBeNull($"{name} is declared").And.Subject.As<Setting>();

    // A declared setting of a known value type, found by name.
    private static Setting<T> Find<T>(string name) => Find(name).Should().BeOfType<Setting<T>>().Subject;

    // A value the setting refuses: the refusal names it and what it accepts, and nothing is written.
    private static void RefusesWritingNothing(string name, string text, string allowed)
    {
        Find(name).Parse(text).Should().Be(new Refused<object?>($"'{text}' is not a valid value for {name}; use {allowed}"));
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse();
    }
}
