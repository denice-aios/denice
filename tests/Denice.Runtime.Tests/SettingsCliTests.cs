// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// The settings commands end to end through <c>Program.Run</c>, each run a new production settings manager as a new Denice
/// process has, against a temporary home that stands in for the user's (never the real user folder): <c>denice settings</c>
/// (every setting as <c>name: value (default: x; from: provider)</c>, with the provider that overrides the saved value),
/// <c>denice settings sources</c>, <c>denice settings set &lt;name&gt; &lt;value&gt;</c>, <c>denice settings null
/// &lt;name&gt;</c> and <c>denice settings reset &lt;name&gt;</c>, a settings file with retired names migrated, and a broken
/// file restored to the last known good (pkg-d4e90c3ce176 broken-settings). The saved settings changed here are the
/// test's own (<see cref="CliSampleSettings"/>).
/// </summary>
public sealed class SettingsCliTests : IDisposable
{
    private const string FileName = "settings.yaml";
    private const string Copy1 = "settings-history/000001-20261116T093000Z.yaml";

    private string? home;

    [Fact]
    public void Settings_ListsEverySetting_WithItsDefaultAndSource()
    {
        using TestLayer t = Begin();
        CliResult result = Run("settings");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardOutput.Should().MatchRegex(@"(?m)^recording\.outputPath: null \(default: null; from: shipped\)\r?$")
            .And.MatchRegex(@"(?m)^run\.diagnosticsScript: null \(default: null; from: shipped\)\r?$")
            .And.MatchRegex(@"(?m)^updates\.enabled: true \(default: true; from: shipped\)\r?$")
            .And.MatchRegex(@"(?m)^updates\.channel: stable \(default: stable; from: shipped\)\r?$")
            .And.NotContain("run.duration").And.NotContain("run.record").And.NotContain("updates.checkIntervalHours")
            .And.NotContain("webengine.gpuProcess").And.NotContain("browser.profile").And.NotContain("browser.gpuCopyTimeoutSeconds")
            .And.Contain("cli-sample.colour: red (default: red; from: shipped)")
            .And.Contain("cli-sample.mode: a (default: a; from: shipped)");
    }

    [Fact]
    public void Settings_NamesTheCommandLineAsTheProviderThatOverridesASavedValue()
    {
        using TestLayer t = Begin();
        Run("settings", "set", "browser.debugPort", "9222").ExitCode.Should().Be(0);

        CliResult list = Run("settings", "--updates.channel", "internal", "--updates.enabled", "false");

        list.ExitCode.Should().Be(0, list.StandardError);
        list.StandardOutput.Should().Contain("updates.channel: internal (default: stable; from: command-line)")
            .And.Contain("updates.enabled: false (default: true; from: command-line)")
            .And.Contain("browser.debugPort: 9222 (default: 0; from: settings.yaml)");
    }

    [Fact]
    public void SettingsSources_ListsTheProvidersInOrder_HighestFirst()
    {
        using TestLayer t = Begin();
        CliResult result = Run("settings", "sources");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).Should().Equal(
            "Settings sources, highest first (an earlier source wins):",
            "command-line",
            "diagnostics",
            "settings.yaml (writable)",
            "shipped");
    }

    [Fact]
    public void SettingsSet_ChangesTheValueTheNextRunShows()
    {
        using TestLayer t = Begin();
        CliResult set = Run("settings", "set", "cli-sample.colour", "green");
        CliResult list = Run("settings");

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.TrimEnd().Should().Be("cli-sample.colour: green (default: red; from: settings.yaml)");
        list.StandardOutput.Should().Contain("cli-sample.colour: green (default: red; from: settings.yaml)");
    }

    [Fact]
    public void SettingsSet_OfAnAtStartupSetting_ShowsTheNewCurrentValue()
    {
        using TestLayer t = Begin();
        CliResult set = Run("settings", "set", "cli-sample.mode", "b");

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.TrimEnd().Should().Be("cli-sample.mode: b (default: a; from: settings.yaml)");
    }

    [Fact]
    public void SettingsSet_OfAnInvalidValue_FailsWithTheReason_AndWritesNothing()
    {
        using TestLayer t = Begin();
        CliResult result = Run("settings", "set", "cli-sample.colour", "pink");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("'pink' is not a valid value for cli-sample.colour; use red or green or blue.");
        Run("settings").StandardOutput.Should().Contain("cli-sample.colour: red (default: red; from: shipped)");
    }

    [Theory]
    [InlineData("recording.outputPath", "out.mp4", "recording.outputPath cannot be saved: it has no persistent storage.")]
    [InlineData("recording.size", "1920x1080", "recording.size cannot be saved: it has no persistent storage.")]
    [InlineData("orb.zoom", "200%", "orb.zoom cannot be saved: it has no persistent storage.")]
    [InlineData("updates.enabled", "false", "updates.enabled cannot be saved: it has no persistent storage.")]
    [InlineData("updates.channel", "internal", "updates.channel cannot be saved: its Server storage is not available.")]
    public void SettingsSet_OfASettingWithNoLocalStorage_IsRefused(string name, string value, string refusal)
    {
        using TestLayer t = Begin();
        CliResult result = Run("settings", "set", name, value);

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain(refusal);
    }

    [Fact]
    public void SettingsNull_SavesAnExplicitNull_AndRefusesASettingThatHasNone()
    {
        using TestLayer t = Begin();
        CliResult set = Run("settings", "null", "cli-sample.note");
        CliResult list = Run("settings");
        CliResult refused = Run("settings", "null", "cli-sample.colour");

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.TrimEnd().Should().Be("cli-sample.note: null (default: none yet; from: settings.yaml)");
        list.StandardOutput.Should().Contain("cli-sample.note: null (default: none yet; from: settings.yaml)");
        refused.ExitCode.Should().Be(1);
        refused.StandardError.Should().Contain("cli-sample.colour cannot be null.");
    }

    [Fact]
    public void SettingsSet_OfEmptyText_IsNotNull()
    {
        using TestLayer t = Begin();
        CliResult set = Run("settings", "set", "cli-sample.note", string.Empty);

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.TrimEnd().Should().Be("cli-sample.note: \"\" (default: none yet; from: settings.yaml)");
    }

    [Fact]
    public void SettingsReset_RemovesTheSavedValue_SoTheDefaultAnswers()
    {
        using TestLayer t = Begin();
        Run("settings", "set", "cli-sample.colour", "blue");

        CliResult reset = Run("settings", "reset", "cli-sample.colour");
        CliResult list = Run("settings");

        reset.ExitCode.Should().Be(0, reset.StandardError);
        reset.StandardOutput.Should().Contain("cli-sample.colour: red (default: red; from: shipped)");
        list.StandardOutput.Should().Contain("cli-sample.colour: red (default: red; from: shipped)");
    }

    [Theory]
    [InlineData("run.duration")]
    [InlineData("history")]
    [InlineData("restore")]
    public void RetiredNamesAndCommands_AreGone(string name)
    {
        using TestLayer t = Begin();
        CliResult result = Run("settings", "reset", name);

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain($"'{name}' is not a setting; the settings are ");
        Run("settings", name).ExitCode.Should().NotBe(0);
    }

    [Fact]
    public void SettingsReset_OfAnUnknownName_FailsNamingTheSettings()
    {
        using TestLayer t = Begin();
        CliResult result = Run("settings", "reset", "cli-sample.size");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("'cli-sample.size' is not a setting; the settings are cli-sample.colour, cli-sample.mode, cli-sample.note, ")
            .And.Contain("recording.outputPath").And.Contain("run.diagnosticsScript").And.Contain("updates.channel").And.NotContain("run.duration");
    }

    [Fact]
    public void Settings_WithRetiredNamesInTheFile_BacksItUp_SavesItWithoutThem_AndKeepsTheRest()
    {
        using TestLayer t = Begin();
        const string Original = "updates.enabled: false\nupdates.channel: internal\nwebengine.gpuProcess: in-process\ncli-sample.colour: green\n";
        Seed(FileName, Original);
        string file = SettingsFilePath();

        CliResult result = Run("settings");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardError.Should().StartWith($"Denice removed settings it no longer keeps in {file}: updates.enabled, updates.channel, webengine.gpuProcess. The original file is kept at {file}.backup-");
        result.StandardOutput.Should().Contain("cli-sample.colour: green (default: red; from: settings.yaml)")
            .And.Contain("updates.enabled: true (default: true; from: shipped)");
        ServiceLookup.Get<IFileReader>().ReadAllText(file).Should().EndWith("\ncli-sample.colour: green\n").And.NotContain("updates.");
        Run("settings").StandardError.Should().BeEmpty("the file was saved without them at once");
    }

    [Fact]
    public void Settings_WithABrokenFile_RestoresTheLastKnownGoodAndSaysSo()
    {
        using TestLayer t = Begin();
        Seed(Copy1, "cli-sample.colour: green\n");
        Seed(FileName, "cli-sample.colour: green\ncli-sample.mode: [b]\n");
        string file = SettingsFilePath();

        CliResult result = Run("settings");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardError.Should().StartWith($"The settings file was broken: {file}, line 2: flow style")
            .And.Contain("Denice restored settings version 1 (saved 2026-11-16 09:30:00 UTC; cli-sample.colour: green); ")
            .And.Contain($"the broken file is kept at {file}.broken.");
        result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle();
        result.StandardOutput.Should().Contain("cli-sample.colour: green (default: red; from: settings.yaml)");
        ServiceLookup.Get<IFileReader>().ReadAllText(file + ".broken").Should().Contain("[b]");
    }

    public void Dispose()
    {
        if (home is not null)
        {
            // Outside the test's layer, so the file system the home was made on.
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(home, recursive: true);
        }
    }

    // Writes a file into the user data folder of the test's home.
    private static void Seed(string relativePath, string text) =>
        ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(relativePath, text);

    // Runs the CLI as a new Denice process in the test's home, with the sample settings declared.
    private CliResult Run(params string[] args) => CliRunner.RunAsNewProcess(home!, CliSampleSettings.All, args);

    // The test's layer over the real services, with a fresh temporary home the CLI runs in.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-settings-cli-");
        t.Use(CliRunner.HomeEnvironment(home));
        return t;
    }

    // The one settings.yaml under the temporary home, wherever this OS's per-user folder puts it (on Linux inside the
    // hidden ~/.config, so hidden folders are searched too).
    private string SettingsFilePath() =>
        ServiceLookup.Get<IDirectoryEnumerator>()
            .EnumerateFiles(home!, "settings.yaml", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None })
            .Should().ContainSingle().Subject;
}
