// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// Command-line values enter only through the command-line provider, once, through <see cref="ICommandLineSettings"/>: a
/// refused value applies nothing and names the setting's problem; an accepted one wins over the file for this run and is
/// never saved. The command-line provider is production's one, so these settings are this class's own.
/// </summary>
public sealed class CommandLineSettingsTests
{
    private static readonly Setting<string> Mode = new(
        "cli-sample.mode",
        "A saved setting the command line may give.",
        "a",
        text => text is "a" or "b" ? new Ok<string>(text) : new Refused<string>($"'{text}' is not a or b"),
        value => value,
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: true);

    private static readonly Setting<string> FileOnly = new(
        "cli-sample.fileOnly",
        "A saved setting the command line may not give.",
        "a",
        text => new Ok<string>(text),
        value => value,
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    [Fact]
    public void Apply_GivesTheCommandLineProviderItsValues_WhichWinForThisRunAndAreNeverSaved()
    {
        using var bed = Begin();
        ServiceLookup.Get<ISettings>().Change(Mode, "a");

        IReadOnlyList<string> problems = ServiceLookup.Get<ICommandLineSettings>().Apply(new Dictionary<Setting, string> { [Mode] = "b" });

        problems.Should().BeEmpty();
        ServiceLookup.Get<ISettings>().Read(Mode).Should().Be("b");
        ServiceLookup.Get<ISettings>().Describe(Mode).Should().Be(new SettingValue(
            Mode, "b", new SettingsProviderId("command-line"), new SettingsProviderId("settings.yaml"), new SettingsProviderId("command-line"), null));
        SettingsTestBed.Read().Should().EndWith("\ncli-sample.mode: a\n");
    }

    [Fact]
    public void Apply_RefusesABadValue_AndASettingNotOnTheCommandLine_ApplyingNothing()
    {
        using var bed = Begin();

        IReadOnlyList<string> problems = ServiceLookup.Get<ICommandLineSettings>().Apply(
            new Dictionary<Setting, string> { [Mode] = "c", [FileOnly] = "b" });

        problems.Should().Equal("--cli-sample.mode: 'c' is not a or b", "--cli-sample.fileOnly: cli-sample.fileOnly is not accepted on the command line.");
    }

    private static SettingsTestBed Begin()
    {
        SettingsTestBed bed = SettingsTestBed.Begin();
        bed.Layer.Add<ISettingDeclarations>(new TestSettingDeclarations(Mode, FileOnly));
        return bed;
    }
}
