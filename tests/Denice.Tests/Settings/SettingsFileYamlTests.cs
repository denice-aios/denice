// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using Denice.Settings;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The strict YAML subset <c>settings.yaml</c> is read and written in (moved with the settings.yaml code from
/// Denice.Updates into Denice.Settings): a flat mapping of <c>name: value</c> lines with comments and quoting allowed,
/// every name a registered setting the file holds and every value checked by the setting's own Problem, and everything
/// else refused with a message naming the line.
/// </summary>
public sealed class SettingsFileYamlTests
{
    private const string Source = "settings.yaml";

    [Fact]
    public void Parse_OfNothing_SetsNothing()
    {
        SettingsYaml.Parse(string.Empty, Source, SampleSettings.Saved).Should().BeEmpty();
    }

    [Fact]
    public void Parse_AcceptsCommentsBlankLinesQuotingAndWindowsLineEndings()
    {
        string text = string.Join(
            "\r\n",
            "# Denice settings",
            string.Empty,
            "   ",
            "  # an indented comment",
            "sample.enabled: false   # a trailing comment",
            "sample.channel: 'stable' # after a quote",
            "sample.checkIntervalHours :\t\"12\"",
            string.Empty);

        IReadOnlyDictionary<string, string> values = SettingsYaml.Parse(text, Source, SampleSettings.Saved);

        values.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sample.enabled"] = "false",
            ["sample.channel"] = "stable",
            ["sample.checkIntervalHours"] = "12",
        });
    }

    [Fact]
    public void Parse_KeepsAHashInsideAPlainValueThatDoesNotFollowWhitespace()
    {
        Action act = () => SettingsYaml.Parse("sample.channel: sta#ble", Source, SampleSettings.Saved);

        act.Should().Throw<InvalidDataException>().WithMessage("*'sta#ble' is not a valid value for sample.channel*");
    }

    [Theory]
    [InlineData("sample.channel: 'it''s'", "'it's'")]
    [InlineData("sample.channel: \"a\\\"b\\\\c\"", "'a\"b\\c'")]
    public void Parse_UnescapesQuotedValuesBeforeCheckingThem(string line, string unescaped)
    {
        Action act = () => SettingsYaml.Parse(line, Source, SampleSettings.Saved);

        act.Should().Throw<InvalidDataException>().WithMessage($"*{unescaped} is not a valid value*");
    }

    [Theory]
    [InlineData("sample.enabled", "true")]
    [InlineData("sample.enabled", "false")]
    [InlineData("sample.channel", "pre-release")]
    [InlineData("sample.channel", "stable")]
    [InlineData("sample.checkIntervalHours", "1")]
    [InlineData("sample.checkIntervalHours", "6")]
    [InlineData("sample.checkIntervalHours", "720")]
    public void Parse_AcceptsEveryValidValue(string name, string value)
    {
        SettingsYaml.Parse($"{name}: {value}\n", Source, SampleSettings.Saved).Should().Contain(name, value);
    }

    [Theory]
    [InlineData("sample.enabled", "yes", "true or false")]
    [InlineData("sample.enabled", "True", "true or false")]
    [InlineData("sample.enabled", "1", "true or false")]
    [InlineData("sample.channel", "beta", "pre-release, internal or stable")]
    [InlineData("sample.channel", "Stable", "pre-release, internal or stable")]
    [InlineData("sample.checkIntervalHours", "0", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "721", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "1000", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "06", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "-1", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "+6", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "1.5", "a whole number of hours from 1 to 720")]
    [InlineData("sample.checkIntervalHours", "six", "a whole number of hours from 1 to 720")]
    public void Parse_RefusesAnInvalidValueNamingTheLineAndWhatIsAllowed(string name, string value, string allowed)
    {
        Action act = () => SettingsYaml.Parse($"# header\n{name}: {value}\n", Source, SampleSettings.Saved);

        act.Should().Throw<InvalidDataException>()
            .WithMessage($"settings.yaml, line 2: '{value}' is not a valid value for {name}; use {allowed}.");
    }

    [Theory]
    [InlineData("sample:\n  enabled: true", 1, "sample has no value; empty values and nested settings are not supported.")]
    [InlineData("sample.enabled: true\n  sample.channel: stable", 2, "indented lines are not supported*")]
    [InlineData("sample.enabled:", 1, "sample.enabled has no value*")]
    [InlineData("sample.enabled: # nothing", 1, "sample.enabled has no value*")]
    [InlineData("- sample.enabled: true", 1, "lists are not supported*")]
    [InlineData("sample.enabled: - true", 1, "lists are not supported*")]
    [InlineData("sample.enabled: [true]", 1, "flow style*")]
    [InlineData("{sample.enabled: true}", 1, "flow style*")]
    [InlineData("sample.enabled: &on true", 1, "anchors, aliases and tags*")]
    [InlineData("sample.enabled: *on", 1, "anchors, aliases and tags*")]
    [InlineData("sample.enabled: !!bool true", 1, "anchors, aliases and tags*")]
    [InlineData("sample.enabled: |\n  true", 1, "block scalars*")]
    [InlineData("sample.enabled: >", 1, "block scalars*")]
    [InlineData("sample.enabled: true\n---\nsample.enabled: false", 2, "document markers*")]
    [InlineData("---", 1, "document markers*")]
    [InlineData("...", 1, "document markers*")]
    [InlineData("? sample.enabled\n: true", 1, "complex keys*")]
    [InlineData("%YAML 1.2", 1, "directives*")]
    [InlineData("'sample.enabled': true", 1, "quoted setting names are not supported*")]
    [InlineData("sample.enabled: @on", 1, "'@' cannot start a name or a value.")]
    [InlineData("sample.enabled: true\nsample.channel: stable\nsample.enabled: false", 3, "sample.enabled is already set on line 1*")]
    [InlineData("sample.record: here.mp4", 1, "'sample.record' is not a setting*")]
    [InlineData("sample.colour: red", 1, "'sample.colour' is not a setting; the settings are sample.enabled, sample.channel, sample.checkIntervalHours, sample.gpuProcess.")]
    [InlineData("Sample.Enabled: true", 1, "'Sample.Enabled' is not a setting*")]
    [InlineData("sample.enabled:true", 1, "expected 'name: value'*")]
    [InlineData("sample.enabled", 1, "expected 'name: value'*")]
    [InlineData("sample.enabled: a: b", 1, "a value cannot contain ': '*")]
    [InlineData("sample.enabled: true:", 1, "a value cannot contain ': '*")]
    [InlineData("sample.enabled: 'true", 1, "the quoted value is not closed on this line*")]
    [InlineData("sample.enabled: \"true\"x", 1, "only a comment may follow the closing quote.")]
    [InlineData("sample.enabled: \"true\"#x", 1, "only a comment may follow the closing quote.")]
    [InlineData("sample.enabled: \"tr\\ue\"", 1, "the only escapes supported in double quotes*")]
    [InlineData("sample.enabled: \"true\\", 1, "the only escapes supported in double quotes*")]
    public void Parse_RefusesAnythingOutsideTheSubsetNamingTheLine(string text, int line, string problem)
    {
        Action act = () => SettingsYaml.Parse(text, Source, SampleSettings.Saved);

        act.Should().Throw<InvalidDataException>().WithMessage($"settings.yaml, line {line}: {problem}");
    }

    [Fact]
    public void Format_WritesHeaderCommentsThenOnePlainLinePerSetSettingInListOrder()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sample.checkIntervalHours"] = "12",
            ["sample.enabled"] = "false",
        };

        string text = SettingsYaml.Format(values, SampleSettings.Saved);

        text.Should().EndWith("\nsample.enabled: false\nsample.checkIntervalHours: 12\n");
        text.Should().NotContain("\r");
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Should().OnlyContain(line => line.StartsWith('#') || line.StartsWith("sample.", StringComparison.Ordinal));
        SettingsYaml.Parse(text, Source, SampleSettings.Saved).Should().BeEquivalentTo(values);
    }

    [Fact]
    public void Format_OfNothing_IsOnlyComments()
    {
        string text = SettingsYaml.Format(new Dictionary<string, string>(StringComparer.Ordinal), SampleSettings.Saved);

        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
        SettingsYaml.Parse(text, Source, SampleSettings.Saved).Should().BeEmpty();
    }
}
