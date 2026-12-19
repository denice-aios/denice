// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// A diagnostics script's <c>settings</c> (Tim, Dec 16): the diagnostics-script provider sits above the settings file and
/// below the command line, holds every setting, and never saves; until the script is loaded it passes through and notes
/// every setting read, and a script may not give one read before then; each value is checked by the setting's own parser,
/// and an unknown name, a setting read before the script was loaded, a refused value, and a value that is not one plain
/// value are refused when the script loads, naming the line.
/// </summary>
public sealed class ScriptSettingsTests
{
    private static readonly Setting<string> Mode = new(
        "script-sample.mode",
        "A saved setting the command line and a script may give.",
        "shipped",
        text => text is "shipped" or "file" or "script" or "command-line" ? new Ok<string>(text) : new Refused<string>($"'{text}' is not shipped, file, script or command-line"),
        value => value,
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: true);

    private static readonly Setting<string> Early = new(
        "script-sample.early",
        "A setting read before the script is loaded.",
        "a",
        text => new Ok<string>(text),
        value => value,
        SettingTakesEffect.NextStart,
        saved: false,
        commandLine: true);

    // Each settings section a script may not give: its lines after settings:, the gate that refuses it, and the message.
    public static TheoryData<string[], ScriptGate, string> Refusals() => new()
    {
        { ["  script-sample.mode: loud"], ScriptGate.Meaning, "Line 3: 'loud' is not shipped, file, script or command-line." },
        { ["  script-sample.mode: script", "  script-sample.early: b"], ScriptGate.Meaning, "Line 4: script-sample.early was read before this script was loaded." },
        { ["  script-sample.nothing: 1"], ScriptGate.Meaning, "Line 3: 'script-sample.nothing' is not a setting; the settings are *" },
        { ["  script-sample.mode: [ script ]"], ScriptGate.Shape, "Line 3: script-sample.mode is one value, not a list or a mapping." },
        { [string.Empty], ScriptGate.Shape, "Line 2: settings holds name: value pairs, like settings: { orb.zoom: 200% }." },
    };

    [Fact]
    public void TheCommandLineBeatsTheScript_WhichBeatsTheSettingsFile_AndTheScriptNeverSaves()
    {
        using SettingsTestBed bed = Begin();
        ServiceLookup.Get<ISettings>().Change(Mode, "file");

        Load("  script-sample.mode: script").ApplySettings();

        ServiceLookup.Get<ISettings>().Read(Mode).Should().Be("script", "the script is above the settings file");
        ServiceLookup.Get<ISettings>().Describe(Mode).From.Should().Be(new SettingsProviderId("diagnostics-script"));
        SettingsTestBed.Read().Should().EndWith("\nscript-sample.mode: file\n", "the script's value is never saved");

        ServiceLookup.Get<ICommandLineSettings>().Apply(new Dictionary<Setting, string> { [Mode] = "command-line" }).Should().BeEmpty();

        ServiceLookup.Get<ISettings>().Read(Mode).Should().Be("command-line", "the command line is above the script");
    }

    [Fact]
    public void UntilAScriptIsLoaded_TheProviderPassesThrough_AndNotesEverySettingRead_WhicheverProviderAnswersIt()
    {
        using SettingsTestBed bed = Begin();
        ServiceLookup.Get<ICommandLineSettings>().Apply(new Dictionary<Setting, string> { [Early] = "b" }).Should().BeEmpty();

        ServiceLookup.Get<ISettings>().Read(Mode).Should().Be("shipped");
        ServiceLookup.Get<ISettings>().Read(Early).Should().Be("b", "the command line answers it, and the read is still noted");

        ServiceLookup.Get<IScriptSettings>().Problem(Early, "c").Should().Be("script-sample.early was read before this script was loaded");
        ServiceLookup.Get<IScriptSettings>().Problem(Mode, "script").Should().Be("script-sample.mode was read before this script was loaded");
    }

    [Fact]
    public void ASettingFirstReadAfterTheScriptLoaded_IsNotNoted()
    {
        using SettingsTestBed bed = Begin();
        ServiceLookup.Get<IScriptSettings>().Apply(new Dictionary<Setting, string>());

        ServiceLookup.Get<ISettings>().Read(Mode).Should().Be("shipped");

        ServiceLookup.Get<IScriptSettings>().Problem(Mode, "script").Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Load_RefusesASettingTheScriptMayNotGive_AtItsLine(string[] settings, ScriptGate gate, string message)
    {
        using SettingsTestBed bed = Begin();
        ServiceLookup.Get<ISettings>().Read(Early).Should().Be("a");
        Action load = () => Load(settings);

        ScriptException error = load.Should().Throw<ScriptException>().Which;

        error.Gate.Should().Be(gate);
        error.Message.Should().Match(message);
    }

    [Fact]
    public void AScriptWithoutSettings_GivesNone_AndEverySettingPassesThrough()
    {
        using SettingsTestBed bed = Begin();

        ScriptEngine.Create().Load(TestScripts.Script("- end:")).ApplySettings();

        ServiceLookup.Get<ISettings>().Describe(Mode).From.Should().Be(new SettingsProviderId("shipped"));
    }

    // A script with the settings lines and a run that only ends.
    private static ScriptProgram Load(params string[] settings) =>
        ScriptEngine.Create().Load(TestScripts.Lines([TestScripts.Language, "settings:", .. settings, "run:", "  - end:"]));

    // The settings test bed with this class's settings and fresh values for the diagnostics-script and command-line providers.
    private static SettingsTestBed Begin()
    {
        SettingsTestBed bed = SettingsTestBed.Begin(prepare: t => t
            .Shared<IScriptSettings>(_ => new Denice.Settings.ScriptSettingValues())
            .Shared<ICommandLineSettings>(_ => new Denice.Settings.CommandLineValues()));
        bed.Layer.Add<ISettingDeclarations>(new TestSettingDeclarations(Mode, Early));
        return bed;
    }
}
