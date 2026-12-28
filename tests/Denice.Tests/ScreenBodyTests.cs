// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Denice.Abstractions.Contracts;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Every body and reply in the catalogue, as the core writes it, passes the check the screen applies against the schema
/// the welcome carries (<see cref="ScreenSchemaCheck"/>), and reads back through its own contract to the same JSON:
/// with every field present, and with every field that can be null left out.
/// </summary>
public sealed partial class ScreenBodyTests
{
    /// <summary>Gets each catalogue message's sample bodies and replies.</summary>
    private static IEnumerable<Sample> Samples =>
    [
        Body(DiagnosticsMessages.Facts, new DiagnosticsFacts(
            new OsFacts(CardFact.Known("Windows 11"), CardFact.Known("10.0.26100.4652"), CardFact.Known("NT 10.0.26100"), LogoBrand.Windows, CardFact.Known("24H2"), CardFact.Missing("not in the registry")),
            new CpuFacts(CardFact.Known("AMD"), CardFact.Known("Ryzen 9 7950X"), CardFact.Known("16"), CardFact.Known("32"), CardFact.Known("x64"), LogoBrand.Amd, CardFact.Known("AMD Ryzen 9 7950X 16-Core Processor")))),
        Body(DiagnosticsMessages.Facts, new DiagnosticsFacts(
            new OsFacts(CardFact.Known("Linux"), CardFact.Missing("no os-release"), CardFact.Known("Linux 6.8.0")),
            new CpuFacts(CardFact.Missing("no vendor"), CardFact.Missing("no model name"), CardFact.Known("4"), CardFact.Missing("not read"), CardFact.Known("Arm64")))),
        Body(DiagnosticsMessages.Run, new DiagnosticsRun(new RunStatus(StepState.Failed, "Run ended"), [new RunStep(3, "diagnostics.show: os", StepState.Failed, "Showing the OS", "the card did not finish showing"), new RunStep(4, "end", StepState.Skipped, "Skipped")])),
        Body(DiagnosticsMessages.Run, new DiagnosticsRun(new RunStatus(StepState.Waiting, "Waiting"), [])),
        Body(DiagnosticsMessages.View, new DiagnosticsView(true, [new ShownCard("os", DiagnosticsCard.Os), new ShownCard("cpu", DiagnosticsCard.Cpu)])),
        Body(DiagnosticsMessages.View, new DiagnosticsView(false, [])),
        Body(DiagnosticsMessages.Open, Empty.Value),
        Reply(DiagnosticsMessages.Open, Empty.Value),
        Body(DiagnosticsMessages.Close, Empty.Value),
        Reply(DiagnosticsMessages.Close, Empty.Value),
        Body(DiagnosticsMessages.Show, new ShownCard("cpu", DiagnosticsCard.Cpu)),
        Reply(DiagnosticsMessages.Show, Empty.Value),
        Body(DiagnosticsMessages.Drawn, Empty.Value),
        Reply(DiagnosticsMessages.Drawn, Empty.Value),
    ];

    [Fact]
    public void EveryCatalogueMessageHasASampleBodyAndEveryRequestASampleReply()
    {
        List<Sample> samples = [.. Samples];
        foreach (MessageType message in ScreenProtocol.Catalogue.Messages)
        {
            samples.Should().Contain(sample => sample.Message == message && !sample.IsReply, message.Name);
            if (message.Kind == MessageKind.Request)
            {
                samples.Should().Contain(sample => sample.Message == message && sample.IsReply, message.Name + " reply");
            }
        }
    }

    [Fact]
    public void EveryBodyTheCoreWritesPassesTheScreensCheckAndReadsBackToTheSameJson()
    {
        foreach (Sample sample in Samples)
        {
            JsonObject description = sample.Message.Describe();
            JsonNode schema = description[sample.IsReply ? "reply" : "body"]!;
            string what = sample.Message.Name + (sample.IsReply ? " reply" : string.Empty);

            ScreenSchemaCheck.Check(schema, sample.Written, what).Should().BeNull(sample.Written.ToJsonString());
            JsonNode.DeepEquals(sample.ReadBack(sample.Written), sample.Written).Should().BeTrue(what + ": " + sample.Written.ToJsonString());
        }
    }

    [Fact]
    public void TheScreensCheckRefusesAMissingRequiredFieldAnUndeclaredOneAndAWrongType()
    {
        JsonNode schema = DiagnosticsMessages.Facts.Describe()["body"]!;
        JsonObject facts = Samples.First(sample => sample.Message == DiagnosticsMessages.Facts).Written;

        JsonObject missing = facts.DeepClone().AsObject();
        missing["os"]!.AsObject().Remove("name");
        ScreenSchemaCheck.Check(schema, missing, "facts").Should().Be("facts.os.name is missing");

        JsonObject undeclared = facts.DeepClone().AsObject();
        undeclared["cpu"]!["speed"] = "3 GHz";
        ScreenSchemaCheck.Check(schema, undeclared, "facts").Should().Be("facts.cpu.speed is not allowed");

        JsonObject wrong = facts.DeepClone().AsObject();
        wrong["os"]!["brand"] = "beos";
        ScreenSchemaCheck.Check(schema, wrong, "facts").Should().StartWith("facts.os.brand must be one of");
    }

    [Fact]
    public void AMessageWhoseNullableFieldIsRequiredIsRefusedWhenDeclared() =>
        new Action(() => MessageType.Event("test.lost", MessageSide.Core, LostFieldJson.Default.LostField, retained: false))
            .Should().Throw<ArgumentException>().WithMessage("*LostField.note can be null*");

    private static Sample Body<TBody>(EventMessage<TBody> message, TBody body) =>
        new(message, false, message.Write(body), json => message.Write(message.Read(json)));

    private static Sample Body<TBody, TReply>(RequestMessage<TBody, TReply> message, TBody body) =>
        new(message, false, message.Write(body), json => message.Write(message.Read(json)));

    private static Sample Reply<TBody, TReply>(RequestMessage<TBody, TReply> message, TReply reply) =>
        new(message, true, message.WriteReply(reply), json => message.WriteReply(message.ReadReply(json)));

    /// <summary>A body whose nullable field has no default, so it would be required but left out when null.</summary>
    /// <param name="Note">The field that can be null.</param>
    internal sealed record LostField(string? Note);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(LostField))]
    internal sealed partial class LostFieldJson : JsonSerializerContext;

    /// <summary>A body (or reply) the core writes, and how it reads back and is written again.</summary>
    private sealed record Sample(MessageType Message, bool IsReply, JsonObject Written, Func<JsonObject, JsonObject> ReadBack);
}
