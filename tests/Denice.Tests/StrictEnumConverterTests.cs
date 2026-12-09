// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Denice.Abstractions.Contracts;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The channel's enums travel as exactly their camelCase member names, both ways: every other form is refused, and the
/// names written and the names the welcome's schema lists are the ones the channel has always used.
/// </summary>
public sealed class StrictEnumConverterTests
{
    private static readonly string[] Cards = ["os", "cpu", "message"];

    private static readonly string[] States = ["waiting", "running", "passed", "failed", "stopped", "skipped"];

    private static readonly string[] Brands = ["apple", "windows", "ubuntu", "tux", "intel", "amd", "qualcomm", "arm"];

    /// <summary>Gets every form an enum's wire name is not: another casing, a comma list, a number, empty, undeclared.</summary>
    public static TheoryData<string> RefusedCards => new()
    {
        "\"Os\"",
        "\"OS\"",
        "\"cPu\"",
        "\"CPU\"",
        "\"os, cpu\"",
        "\"os,cpu\"",
        "0",
        "1",
        "\"0\"",
        "\"\"",
        "\" os\"",
        "\"gpu\"",
        "null",
        "true",
    };

    /// <summary>Gets the same forms for a step's state.</summary>
    public static TheoryData<string> RefusedStates => new()
    {
        "\"Passed\"",
        "\"PASSED\"",
        "\"passed, failed\"",
        "2",
        "\"\"",
        "\"done\"",
    };

    [Fact]
    public void EachEnumWritesExactlyTheWireNamesTheChannelHasAlwaysUsed()
    {
        WireNames<MessageKind>().Should().Equal("welcome", "event", "request", "response", "error");
        WireNames<MessageSide>().Should().Equal("core", "screen");
        WireNames<DiagnosticsCard>().Should().Equal(Cards);
        WireNames<StepState>().Should().Equal(States);
        WireNames<LogoBrand>().Should().Equal(Brands);
    }

    [Fact]
    public void EachWireNameReadsBackToItsMember()
    {
        ReadsBack<MessageKind>();
        ReadsBack<MessageSide>();
        ReadsBack<DiagnosticsCard>();
        ReadsBack<StepState>();
        ReadsBack<LogoBrand>();
    }

    [Theory]
    [MemberData(nameof(RefusedCards))]
    public void ACardInAnyOtherFormIsRefused(string json) =>
        new Action(() => JsonSerializer.Deserialize(json, Contract<DiagnosticsCard>()))
            .Should().Throw<JsonException>();

    [Theory]
    [MemberData(nameof(RefusedStates))]
    public void AStateInAnyOtherFormIsRefused(string json) =>
        new Action(() => JsonSerializer.Deserialize(json, Contract<StepState>()))
            .Should().Throw<JsonException>();

    [Theory]
    [MemberData(nameof(RefusedCards))]
    public void ABodyWithACardInAnyOtherFormIsABadBody(string json) =>
        new Action(() => DiagnosticsMessages.Show.Read(JsonNode.Parse($$"""{"key":"k","card":{{json}}}""")!.AsObject()))
            .Should().Throw<MessageException>().Which.Code.Should().Be(MessageFaults.BadBody);

    [Fact]
    public void AValueTheEnumDoesNotDeclareIsNotWritten() =>
        new Action(() => JsonSerializer.Serialize((DiagnosticsCard)7, Contract<DiagnosticsCard>()))
            .Should().Throw<JsonException>();

    [Fact]
    public void TheSchemaListsEachEnumsNamesExactlyAsBefore()
    {
        Same(Body(DiagnosticsMessages.Show)["properties"]!["card"], Listing(Cards));
        Same(Body(DiagnosticsMessages.View)["properties"]!["cards"]!["items"]!["properties"]!["card"], Listing(Cards));

        JsonNode run = Body(DiagnosticsMessages.Run)["properties"]!;
        Same(run["run"]!["properties"]!["state"], Listing(States));
        Same(run["steps"]!["items"]!["properties"]!["state"], Listing(States));

        JsonNode facts = Body(DiagnosticsMessages.Facts)["properties"]!;
        Same(facts["os"]!["properties"]!["brand"], new JsonObject { ["enum"] = new JsonArray([.. Brands.Select(name => (JsonNode?)name), null]), ["default"] = null });
        Same(facts["cpu"]!["properties"]!["brand"], new JsonObject { ["enum"] = new JsonArray([.. Brands.Select(name => (JsonNode?)name), null]), ["default"] = null });
    }

    [Fact]
    public void TheWelcomeNamesEachMessagesSideAndKindAsBefore()
    {
        JsonObject show = DiagnosticsMessages.Show.Describe();
        ((string?)show["from"]).Should().Be("core");
        ((string?)show["kind"]).Should().Be("request");
    }

    private static JsonTypeInfo<T> Contract<T>() => (JsonTypeInfo<T>)ScreenJson.Default.GetTypeInfo(typeof(T))!;

    private static string?[] WireNames<T>()
        where T : struct, Enum =>
        [.. Enum.GetValues<T>().Select(member => JsonSerializer.SerializeToNode(member, Contract<T>())!.GetValue<string>())];

    private static void ReadsBack<T>()
        where T : struct, Enum
    {
        foreach (T member in Enum.GetValues<T>())
        {
            string json = JsonSerializer.Serialize(member, Contract<T>());
            JsonSerializer.Deserialize(json, Contract<T>()).Should().Be(member, json);
        }
    }

    private static JsonNode Body(MessageType message) => message.Describe()["body"]!;

    private static JsonObject Listing(string[] names) => new() { ["enum"] = new JsonArray([.. names.Select(name => (JsonNode?)name)]) };

    private static void Same(JsonNode? actual, JsonNode expected) =>
        JsonNode.DeepEquals(actual, expected).Should().BeTrue($"the schema is {actual?.ToJsonString()}, not {expected.ToJsonString()}");
}
