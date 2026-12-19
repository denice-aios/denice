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
/// The settings commands end to end through <c>Program.Run</c>, all through <see cref="ISettings"/>, against a temporary
/// home that stands in for the user's (never the real user folder): <c>denice settings</c> (every setting, the run settings
/// included, as <c>name: value (default: x; from: provider)</c>), <c>denice settings sources</c>, <c>denice settings set
/// &lt;name&gt; &lt;value&gt;</c>, <c>denice settings reset &lt;name&gt;</c>, <c>denice settings history</c>, and <c>denice
/// settings restore &lt;number&gt;</c>, and a broken file restored to the last known good (pkg-d4e90c3ce176
/// broken-settings). The saved settings changed here are the test's own (<see cref="CliSampleSettings"/>).
/// </summary>
public sealed class SettingsCliTests : IDisposable
{
    // The settings file and two saved copies of it, as earlier starts left them: settings.yaml is loaded once per start, so
    // a test that needs history puts it in the user data folder before the command runs.
    private const string FileName = "settings.yaml";
    private const string Copy1 = "settings-history/000001-20261116T093000Z.yaml";
    private const string Copy2 = "settings-history/000002-20261116T093100Z.yaml";

    private string? home;

    [Fact]
    public void Settings_ListsEverySetting_TheRunSettingsIncluded_WithItsDefaultAndSource()
    {
        using TestLayer t = Begin();
        CliResult result = CliRunner.RunInHome(home!, "settings");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardOutput.Should().MatchRegex(@"(?m)^run\.record: none \(default: none; from: shipped\)\r?$")
            .And.MatchRegex(@"(?m)^run\.duration: none \(default: none; from: shipped\)\r?$")
            .And.MatchRegex(@"(?m)^run\.diagnosticsScript: none \(default: none; from: shipped\)\r?$")
            .And.Contain("cli-sample.colour: red (default: red; from: shipped)")
            .And.Contain("cli-sample.mode: a (default: a; from: shipped)");
    }

    [Fact]
    public void Settings_NamesTheProviderThatOverridesASavedValue()
    {
        using TestLayer t = Begin();
        CliRunner.RunInHome(home!, "settings", "set", "cli-sample.colour", "green");
        t.Settings(s => s.Override(CliSampleSettings.Colour, "blue"));

        CliResult list = CliRunner.RunInHome(home!, "settings");

        list.StandardOutput.Should().Contain("cli-sample.colour: blue (default: red; from: test 2; overridden by: test 2)");
    }

    [Fact]
    public void SettingsSources_ListsTheProvidersInOrder_LowestFirst()
    {
        using TestLayer t = Begin();
        CliResult result = CliRunner.RunInHome(home!, "settings", "sources");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).Should().Equal(
            "Settings sources, lowest first (a later source wins):",
            "shipped",
            "settings.yaml (writable; keeps history)",
            "diagnostics-script",
            "command-line",
            "test 2",
            "test 3");
    }

    [Fact]
    public void SettingsSet_ChangesTheValueTheListShows()
    {
        using TestLayer t = Begin();
        CliResult set = CliRunner.RunInHome(home!, "settings", "set", "cli-sample.colour", "green");
        CliResult list = CliRunner.RunInHome(home!, "settings");

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.TrimEnd().Should().Be("cli-sample.colour: green (default: red; from: settings.yaml)");
        list.StandardOutput.Should().Contain("cli-sample.colour: green (default: red; from: settings.yaml)");
    }

    [Fact]
    public void SettingsSet_OfARestartSetting_ShowsItPendingUntilRestart()
    {
        using TestLayer t = Begin();
        CliResult set = CliRunner.RunInHome(home!, "settings", "set", "cli-sample.mode", "b");

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.Should().Contain("cli-sample.mode: ").And.Contain("pending until restart: b)");
    }

    [Fact]
    public void SettingsSet_OfAnInvalidValue_FailsWithTheReason()
    {
        using TestLayer t = Begin();
        CliResult result = CliRunner.RunInHome(home!, "settings", "set", "cli-sample.colour", "pink");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("'pink' is not a valid value for cli-sample.colour; use red or green or blue");
    }

    [Fact]
    public void SettingsSet_FixesTheRecordingSize_AndRefusesAnOddOne()
    {
        using TestLayer t = Begin();
        CliResult set = CliRunner.RunInHome(home!, "settings", "set", "recording.size", "1920x1080");
        CliResult odd = CliRunner.RunInHome(home!, "settings", "set", "recording.size", "1921x1080");

        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.Should().Contain("recording.size: ").And.Contain("pending until restart: 1920x1080)");
        odd.ExitCode.Should().Be(1);
        odd.StandardError.Should().Contain("'1921x1080' is not a valid value for recording.size; use window, or <width>x<height> in even pixels from 320x240 to 3840x2160");
    }

    [Fact]
    public void SettingsSet_PutsTheWebEnginesGraphicsInTheirOwnProcess_AsTheDiagnosticsRunDoes()
    {
        using TestLayer t = Begin();
        CliResult before = CliRunner.RunInHome(home!, "settings");
        CliResult set = CliRunner.RunInHome(home!, "settings", "set", "webengine.gpuProcess", "own-process");
        CliResult wrong = CliRunner.RunInHome(home!, "settings", "set", "webengine.gpuProcess", "out");

        before.StandardOutput.Should().Contain("webengine.gpuProcess: own-process");
        set.ExitCode.Should().Be(0, set.StandardError);
        set.StandardOutput.Should().Contain("webengine.gpuProcess: own-process");
        wrong.ExitCode.Should().Be(1);
        wrong.StandardError.Should().Contain("'out' is not a valid value for webengine.gpuProcess; use in-process or own-process");
    }

    [Fact]
    public void SettingsSet_OfARunSetting_IsRefused_ForItIsNeverSaved()
    {
        using TestLayer t = Begin();
        CliResult result = CliRunner.RunInHome(home!, "settings", "set", "run.record", "out.mp4");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("run.record cannot be saved: no writable settings provider holds it.");
    }

    [Fact]
    public void SettingsSet_OfTheOrbZoom_IsRefused_ForItIsNeverSaved()
    {
        using TestLayer t = Begin();
        CliResult result = CliRunner.RunInHome(home!, "settings", "set", "orb.zoom", "200%");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("orb.zoom cannot be saved: no writable settings provider holds it.");
    }

    [Fact]
    public void SettingsReset_ReturnsTheSettingToItsDefault()
    {
        using TestLayer t = Begin();
        CliRunner.RunInHome(home!, "settings", "set", "cli-sample.colour", "blue");

        CliResult reset = CliRunner.RunInHome(home!, "settings", "reset", "cli-sample.colour");
        CliResult list = CliRunner.RunInHome(home!, "settings");

        reset.ExitCode.Should().Be(0, reset.StandardError);
        reset.StandardOutput.Should().Contain("cli-sample.colour: red (default: red; from: shipped)");
        list.StandardOutput.Should().Contain("cli-sample.colour: red (default: red; from: shipped)");
    }

    [Fact]
    public void SettingsReset_OfAnUnknownName_FailsNamingTheSettings()
    {
        using TestLayer t = Begin();
        CliResult result = CliRunner.RunInHome(home!, "settings", "reset", "cli-sample.size");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("'cli-sample.size' is not a setting; the settings are ")
            .And.Contain("run.record").And.Contain("run.diagnosticsScript")
            .And.Contain("cli-sample.colour, cli-sample.mode");
    }

    [Fact]
    public void SettingsRestore0_ReturnsEverySettingToItsDefault()
    {
        using TestLayer t = Begin();
        CliRunner.RunInHome(home!, "settings", "set", "cli-sample.colour", "green");

        CliResult restore = CliRunner.RunInHome(home!, "settings", "restore", "0");
        CliResult list = CliRunner.RunInHome(home!, "settings");

        restore.ExitCode.Should().Be(0, restore.StandardError);
        restore.StandardOutput.Should().StartWith("Restored settings version 0 (the original; every default).");
        list.StandardOutput.Should().Contain("cli-sample.colour: red (default: red; from: shipped)");
    }

    [Fact]
    public void Settings_WithABrokenFile_RestoresTheLastKnownGoodAndSaysSo()
    {
        using TestLayer t = Begin();
        Seed(Copy1, "cli-sample.colour: green\n");
        Seed(FileName, "cli-sample.colour: green\ncli-sample.mode: [b]\n");
        string file = SettingsFilePath();

        CliResult result = CliRunner.RunInHome(home!, "settings");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardError.Should().StartWith($"The settings file was broken: {file}, line 2: flow style")
            .And.Contain("Denice restored settings version 1 (saved 2026-11-16 09:30:00 UTC; cli-sample.colour: green); ")
            .And.Contain($"the broken file is kept at {file}.broken.");
        result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle();
        result.StandardOutput.Should().Contain("cli-sample.colour: green (default: red; from: settings.yaml)");
        ServiceLookup.Get<IFileReader>().ReadAllText(file + ".broken").Should().Contain("[b]");
    }

    [Fact]
    public void SettingsHistory_ListsTheSavedVersionsNewestFirst_ThenVersion0()
    {
        using TestLayer t = Begin();
        Seed(Copy1, "cli-sample.colour: green\n");
        Seed(Copy2, "cli-sample.colour: green\ncli-sample.mode: b\n");

        CliResult result = CliRunner.RunInHome(home!, "settings", "history");

        result.ExitCode.Should().Be(0, result.StandardError);
        result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).Should().Equal(
            "Settings history, newest first (restore one with: denice settings restore <number>):",
            "version 1 (saved 2026-11-16 09:31:00 UTC; cli-sample.colour: green, cli-sample.mode: b)",
            "version 2 (saved 2026-11-16 09:30:00 UTC; cli-sample.colour: green)",
            "version 0 (the original; every default)");
    }

    [Fact]
    public void SettingsRestore_OfASavedVersion_MakesItCurrent()
    {
        using TestLayer t = Begin();
        Seed(Copy1, "cli-sample.colour: blue\n");
        Seed(Copy2, "cli-sample.colour: green\n");

        CliResult restore = CliRunner.RunInHome(home!, "settings", "restore", "2");
        CliResult list = CliRunner.RunInHome(home!, "settings");

        restore.ExitCode.Should().Be(0, restore.StandardError);
        restore.StandardOutput.TrimEnd().Should().Be("Restored settings version 2 (saved 2026-11-16 09:30:00 UTC; cli-sample.colour: blue).");
        list.StandardOutput.Should().Contain("cli-sample.colour: blue (default: red; from: settings.yaml)");
    }

    [Fact]
    public void SettingsRestore_OfAVersionThatDoesNotExist_FailsNamingTheVersions()
    {
        using TestLayer t = Begin();
        Seed(Copy1, "cli-sample.colour: green\n");

        CliResult result = CliRunner.RunInHome(home!, "settings", "restore", "5");

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("There is no settings version 5; the versions are 0 to 1 (see 'denice settings history').");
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

    // The test's layer over the real services, with the sample settings and a fresh temporary home the CLI runs in.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Add<ISettingDeclarations>(new TestSettingDeclarations(CliSampleSettings.All));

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
