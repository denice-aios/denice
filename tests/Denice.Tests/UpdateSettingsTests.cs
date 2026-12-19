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
/// The update settings Updates declares (<see cref="UpdateSettings"/>): registered by production, each taking effect at
/// once, saved and not on the command line, with its default, the values it accepts, and the reason it gives for one it
/// refuses.
/// </summary>
public sealed class UpdateSettingsTests
{
    [Fact]
    public void Production_RegistersTheUpdateSettings_WithTheirFacts()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ISettingsCatalog catalog = ServiceLookup.Get<ISettingsCatalog>();

        Setting[] updates = [UpdateSettings.Enabled, UpdateSettings.Channel, UpdateSettings.CheckInterval];
        updates.Select(setting => catalog.Find(setting.Name)).Should().Equal(updates);
        updates.Select(setting => setting.Name).Should().Equal("updates.enabled", "updates.channel", "updates.checkIntervalHours");
        updates.Should().OnlyContain(setting => setting.TakesEffect == SettingTakesEffect.Immediately && setting.Saved && !setting.CommandLine);
        updates.Should().OnlyContain(setting => setting.Description.Length > 0);
    }

    [Fact]
    public void TheDefaults_AreOnStableEverySixHours()
    {
        UpdateSettings.Enabled.Default.Should().BeTrue();
        UpdateSettings.Channel.Default.Should().Be(UpdateChannel.Stable);
        UpdateSettings.CheckInterval.Default.Should().Be(TimeSpan.FromHours(6));
        new[] { UpdateSettings.Enabled.DefaultText, UpdateSettings.Channel.DefaultText, UpdateSettings.CheckInterval.DefaultText }
            .Should().Equal("true", "stable", "6");
    }

    [Theory]
    [InlineData("stable", UpdateChannel.Stable)]
    [InlineData("pre-release", UpdateChannel.PreRelease)]
    [InlineData("internal", UpdateChannel.Internal)]
    public void EveryChannel_ReadsAndWritesAsItsWord(string text, UpdateChannel channel)
    {
        UpdateSettings.Channel.Parse(text).Should().Be(new Ok<UpdateChannel>(channel));
        UpdateSettings.Channel.Format(channel).Should().Be(text);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheSwitch_ReadsAndWritesAsTrueOrFalse(string text, bool enabled)
    {
        UpdateSettings.Enabled.Parse(text).Should().Be(new Ok<bool>(enabled));
        UpdateSettings.Enabled.Format(enabled).Should().Be(text);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("24", 24)]
    [InlineData("720", 720)]
    public void TheInterval_ReadsAndWritesAsWholeHours(string text, int hours)
    {
        UpdateSettings.CheckInterval.Parse(text).Should().Be(new Ok<TimeSpan>(TimeSpan.FromHours(hours)));
        UpdateSettings.CheckInterval.Format(TimeSpan.FromHours(hours)).Should().Be(text);
    }

    [Theory]
    [InlineData("updates.enabled", "on", "true or false")]
    [InlineData("updates.enabled", "True", "true or false")]
    [InlineData("updates.channel", "nightly", "pre-release, internal or stable")]
    [InlineData("updates.channel", "Stable", "pre-release, internal or stable")]
    [InlineData("updates.checkIntervalHours", "0", "a whole number of hours from 1 to 720")]
    [InlineData("updates.checkIntervalHours", "06", "a whole number of hours from 1 to 720")]
    [InlineData("updates.checkIntervalHours", "721", "a whole number of hours from 1 to 720")]
    [InlineData("updates.checkIntervalHours", "+6", "a whole number of hours from 1 to 720")]
    [InlineData("updates.checkIntervalHours", "", "a whole number of hours from 1 to 720")]
    public void AValueASettingDoesNotAccept_IsRefusedNamingWhatItAccepts(string name, string text, string allowed)
    {
        Setting setting = new Setting[] { UpdateSettings.Enabled, UpdateSettings.Channel, UpdateSettings.CheckInterval }
            .Single(each => string.Equals(each.Name, name, StringComparison.Ordinal));

        setting.Problem(text).Should().Be($"'{text}' is not a valid value for {name}; use {allowed}");
    }
}
