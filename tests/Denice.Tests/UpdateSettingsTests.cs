// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The update settings Updates declares (<see cref="UpdateSettings"/>): updates.enabled, kept for this execution only
/// (no storage, default true), and updates.channel, kept by the future Server provider (default stable); both read at
/// every use and both accepted on the command line, with the values they accept and the reason for one they refuse. The
/// check interval is a fixed six hours, not a setting.
/// </summary>
public sealed class UpdateSettingsTests
{
    [Fact]
    public void Production_DeclaresTheUpdateSettings_WithTheirFacts()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ISettings settings = ServiceLookup.Get<ISettings>();

        UpdateSettings.Declarations.Should().Equal(UpdateSettings.Enabled, UpdateSettings.Channel);
        UpdateSettings.Declarations.Select(setting => settings.Find(setting.Name)).Should().Equal(UpdateSettings.Declarations);
        UpdateSettings.Declarations.Select(setting => setting.Name).Should().Equal("updates.enabled", "updates.channel");
        UpdateSettings.Enabled.Storage.Should().Be(SettingStorage.None);
        UpdateSettings.Channel.Storage.Should().Be(SettingStorage.Server);
        UpdateSettings.Declarations.Should().OnlyContain(setting =>
            setting.Timing == SettingTiming.Immediate && setting.AllowCLI && !setting.AllowsNull && setting.Description.Length > 0);
        settings.Find("updates.checkIntervalHours").Should().BeNull();
    }

    [Fact]
    public void TheDefaults_AreOnAndStable_AndTheIntervalIsAFixedSixHours()
    {
        UpdateSettings.Enabled.DefaultValue.Should().Be(true);
        UpdateSettings.Channel.DefaultValue.Should().Be(UpdateChannel.Stable);
        new[] { UpdateSettings.Enabled.Format(true), UpdateSettings.Channel.Format(UpdateChannel.Stable) }.Should().Equal("true", "stable");
        UpdateLoop.CheckInterval.Should().Be(TimeSpan.FromHours(6));
    }

    [Theory]
    [InlineData("stable", UpdateChannel.Stable)]
    [InlineData("pre-release", UpdateChannel.PreRelease)]
    [InlineData("internal", UpdateChannel.Internal)]
    public void EveryChannel_ReadsAndWritesAsItsWord(string text, UpdateChannel channel)
    {
        UpdateSettings.Channel.Parse(text).Should().Be(new Ok<object?>(channel));
        UpdateSettings.Channel.Format(channel).Should().Be(text);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheSwitch_ReadsAndWritesAsTrueOrFalse(string text, bool enabled)
    {
        UpdateSettings.Enabled.Parse(text).Should().Be(new Ok<object?>(enabled));
        UpdateSettings.Enabled.Format(enabled).Should().Be(text);
    }

    [Theory]
    [InlineData("updates.enabled", "on", "true or false")]
    [InlineData("updates.enabled", "True", "true or false")]
    [InlineData("updates.enabled", "", "true or false")]
    [InlineData("updates.channel", "nightly", "pre-release, internal or stable")]
    [InlineData("updates.channel", "Stable", "pre-release, internal or stable")]
    public void AValueASettingDoesNotAccept_IsRefusedNamingWhatItAccepts(string name, string text, string allowed)
    {
        Setting setting = UpdateSettings.Declarations.Single(each => string.Equals(each.Name, name, StringComparison.Ordinal));

        setting.Parse(text).Should().Be(new Refused<object?>($"'{text}' is not a valid value for {name}; use {allowed}"));
    }

    [Fact]
    public void NeitherSettingTakesNull()
    {
        UpdateSettings.Declarations.Should().OnlyContain(setting => setting.Parse(null) is Refused<object?>);
    }
}
