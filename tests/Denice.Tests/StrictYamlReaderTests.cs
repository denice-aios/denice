// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Denice.Yaml;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Denice's own strict YAML reader (Denice.Yaml): the nested subset the script language needs, every node with its
/// line, and every refusal naming its line. The scripts are the ones on the design site's script-language page.
/// </summary>
public sealed class StrictYamlReaderTests
{
    private static readonly string YourScript = Lines(
        "language: denice-script/1",
        "run:",
        "  - call:",
        "      action: diagnostics.show",
        "      with: { card: os }",
        "  - call:",
        "      action: diagnostics.show",
        "      with: { card: cpu }",
        "  - end:");

    [Fact]
    public void Read_YourScript_GivesTheTreeWithEveryLine()
    {
        string tree = Describe(YamlReader.Read(YourScript));

        tree.Should().Be(Lines(
            "map@1",
            "  language@1: 'denice-script/1'@1",
            "  run@2: list@3",
            "    map@3",
            "      call@3: map@4",
            "        action@4: 'diagnostics.show'@4",
            "        with@5: map@5",
            "          card@5: 'os'@5",
            "    map@6",
            "      call@6: map@7",
            "        action@7: 'diagnostics.show'@7",
            "        with@8: map@8",
            "          card@8: 'cpu'@8",
            "    map@9",
            "      end@9: empty@9"));
    }

    [Fact]
    public void Read_TheSwitchAndLoopSample_GivesTheTreeWithEveryLine()
    {
        string text = Lines(
            "language: denice-script/1",
            "run:",
            "  - switch:",
            "      on: { fact: os.type }",
            "      cases:",
            "        - match: [macos]",
            "          do:",
            "            - call: { action: diagnostics.show, with: { card: os } }",
            "        - match: [windows, linux]",
            "          do:",
            "            - call: { action: diagnostics.show, with: { card: os } }",
            "            - call: { action: diagnostics.show, with: { card: cpu } }",
            "      default:",
            "        - end:",
            "  - for-each:",
            "      in: { fact: gpus }",
            "      as: gpu",
            "      do:",
            "        - if:",
            "            test: { equal: [ { var: gpu.software }, true ] }",
            "            then:",
            "              - call: { action: sample.note, with: { text: \"Software drawing\" } }",
            "  - end:");

        var root = (YamlMapping)YamlReader.Read(text);
        var run = (YamlSequence)root.Find("run")!.Value;
        var forEach = (YamlMapping)Step(run.Items[1], "for-each");
        var ifStep = (YamlMapping)Step(((YamlSequence)forEach.Find("do")!.Value).Items[0], "if");
        var then = (YamlSequence)ifStep.Find("then")!.Value;

        run.Items.Select(item => item.Line).Should().Equal(3, 15, 23);
        Describe(ifStep.Find("test")!.Value).Should().Be(Lines(
            "map@20",
            "  equal@20: list@20",
            "    map@20",
            "      var@20: 'gpu.software'@20",
            "    'true'@20"));
        Describe(then.Items[0]).Should().Contain("text@22: \"Software drawing\"@22");
        root.LastLine.Should().Be(23);
        forEach.LastLine.Should().Be(22);
    }

    [Fact]
    public void Read_KeepsQuotingCommentsAndTheEmptyFlowNodes()
    {
        string text = Lines(
            "# a comment line",
            "a: 'it''s' # after a quote",
            "b: \"x\\\"y\"",
            "c: plain words   # a trailing comment",
            "d: {}",
            "e: []",
            "f: [ 'q', \"r\", { g: h, }, ]",
            "'quoted key': 1");

        Describe(YamlReader.Read(text)).Should().Be(Lines(
            "map@2",
            "  a@2: \"it's\"@2",
            "  b@3: \"x\"y\"@3",
            "  c@4: 'plain words'@4",
            "  d@5: map@5",
            "  e@6: list@6",
            "  f@7: list@7",
            "    \"q\"@7",
            "    \"r\"@7",
            "    map@7",
            "      g@7: 'h'@7",
            "  quoted key@8: '1'@8"));
    }

    [Fact]
    public void Read_AListMaySitAtItsKeysIndentation()
    {
        string text = Lines("run:", "- end:", "- end:", "after: 1");

        Describe(YamlReader.Read(text)).Should().Be(Lines(
            "map@1",
            "  run@1: list@2",
            "    map@2",
            "      end@2: empty@2",
            "    map@3",
            "      end@3: empty@3",
            "  after@4: '1'@4"));
    }

    [Fact]
    public void Read_ListsInsideListsAndItemsBelowTheirDash()
    {
        string text = Lines("- - a", "  - b", "-", "  c: d", "- # nothing", "- e");

        Describe(YamlReader.Read(text)).Should().Be(Lines(
            "list@1",
            "  list@1",
            "    'a'@1",
            "    'b'@2",
            "  map@4",
            "    c@4: 'd'@4",
            "  empty@5",
            "  'e'@6"));
    }

    [Fact]
    public void Read_ADuplicateKey_NamesBothLines_AsThePageSays()
    {
        string text = Lines(
            "language: denice-script/1",
            "run:",
            "  - call:",
            "      action: diagnostics.show",
            "      with: { card: os }",
            "      with: { card: cpu }",
            "  - end:");

        Refusal(text).Should().Be("Line 6: \u201cwith\u201d is already on line 5. A key appears once.");
    }

    [Theory]
    [InlineData("a: { b: 1, b: 2 }", "Line 1: \u201cb\u201d is already on line 1. A key appears once.")]
    [InlineData("a: &anchor 1", "Line 1: Anchors, aliases and tags ('&', '*', '!') are not supported.")]
    [InlineData("a: *alias", "Line 1: Anchors, aliases and tags ('&', '*', '!') are not supported.")]
    [InlineData("a: !tag 1", "Line 1: Anchors, aliases and tags ('&', '*', '!') are not supported.")]
    [InlineData("a: [ !tag 1 ]", "Line 1: Anchors, aliases and tags ('&', '*', '!') are not supported.")]
    [InlineData("a: |", "Line 1: Block scalars ('|', '>') are not supported; write the value on the same line.")]
    [InlineData("a: >", "Line 1: Block scalars ('|', '>') are not supported; write the value on the same line.")]
    [InlineData("? a", "Line 1: Complex keys ('?') are not supported.")]
    [InlineData("%YAML 1.2", "Line 1: Directives ('%') are not supported.")]
    [InlineData("&a b: 1", "Line 1: Anchors, aliases and tags ('&', '*', '!') are not supported.")]
    [InlineData(": 1", "Line 1: A key is missing before ':'.")]
    [InlineData("a: b: c", "Line 1: A value cannot contain ': ' (that would start a nested mapping).")]
    [InlineData("a: 'open", "Line 1: The quoted value is not closed on this line; values spanning lines are not supported.")]
    [InlineData("a: 'x' y", "Line 1: Only a comment may follow the closing quote.")]
    [InlineData("a: [ x ] y", "Line 1: Only a comment may follow the closing bracket.")]
    [InlineData("a: [ x", "Line 1: The '[' is not closed on this line; flow { } and [ ] stay on one line.")]
    [InlineData("a: { b: 1", "Line 1: The '{' is not closed on this line; flow { } and [ ] stay on one line.")]
    [InlineData("a: [ x # comment ]", "Line 1: The '[' is not closed on this line; flow { } and [ ] stay on one line.")]
    [InlineData("a: [ x y: z ]", "Line 1: Expected ',' or ']' after a value, not ':'.")]
    [InlineData("a: [ x, , y ]", "Line 1: A value is missing.")]
    [InlineData("a: { b }", "Line 1: Expected ':' after the key \u201cb\u201d.")]
    [InlineData("a: [ - x ]", "Line 1: A list item ('- ') cannot be inside { } or [ ]; separate the items with commas.")]
    [InlineData("a: - x", "Line 1: A list cannot start on its key's line; put each item on its own line.")]
    [InlineData("a: [ `x ]", "Line 1: '`' cannot start a name or a value.")]
    public void Read_RefusesWhatIsOutsideTheSubset_NamingTheLine(string text, string message)
    {
        Refusal(text).Should().Be(message);
    }

    [Theory]
    [InlineData("a: 1\n---\nb: 2", "Line 2: Document markers ('---', '...') are not supported; the file holds exactly one document.")]
    [InlineData("a: 1\n...", "Line 2: Document markers ('---', '...') are not supported; the file holds exactly one document.")]
    [InlineData("a:\n\tb: 1", "Line 2: A tab cannot indent a line; indent with spaces.")]
    [InlineData("a:\n  b: 1\n c: 2", "Line 3: This line does not line up with the lines it belongs with.")]
    [InlineData("a: 1\n  b: 2", "Line 2: This line does not line up with the lines it belongs with.")]
    [InlineData("a: 1\n- b", "Line 2: A list item cannot sit among the keys of a mapping; put the list under a key that ends in ':'.")]
    [InlineData("a: 1\nb", "Line 2: Expected 'key: value' here, like the lines above it.")]
    [InlineData("just text\nmore", "Line 2: This line does not line up with the lines it belongs with.")]
    [InlineData("# only a comment\n", "Line 1: The document is empty.")]
    public void Read_RefusesBadStructure_NamingTheLine(string text, string message)
    {
        Refusal(text).Should().Be(message);
    }

    [Fact]
    public void Read_CountsWindowsLineEndingsAndSkippedLinesInTheLineNumbers()
    {
        string text = "a: 1\r\n\r\n# note\r\nb: 2\r\nb: 3\r\n";

        Refusal(text).Should().Be("Line 5: \u201cb\u201d is already on line 4. A key appears once.");
    }

    [Fact]
    public void YamlException_KeepsTheLine_AndHasTheStandardConstructors()
    {
        var error = new YamlException(7, "Something is wrong.");
        var inner = new InvalidOperationException("inner");

        error.Line.Should().Be(7);
        error.Message.Should().Be("Line 7: Something is wrong.");
        new YamlException().Line.Should().Be(0);
        new YamlException("plain").Message.Should().Be("plain");
        new YamlException("wrapped", inner).InnerException.Should().BeSameAs(inner);
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    // The value of a one-key step mapping, such as the mapping under "- for-each:".
    private static YamlNode Step(YamlNode item, string key) => ((YamlMapping)item).Find(key)!.Value;

    private static string Refusal(string text)
    {
        Action read = () => YamlReader.Read(text);
        return read.Should().Throw<YamlException>().Which.Message;
    }

    // The tree as indented lines: each node's kind (or quoted text) with its line, each entry's key with its line.
    private static string Describe(YamlNode node)
    {
        var lines = new List<string>();
        Describe(node, string.Empty, string.Empty, lines);
        return string.Join("\n", lines);
    }

    private static void Describe(YamlNode node, string indent, string label, List<string> lines)
    {
        var text = new StringBuilder(indent).Append(label);
        switch (node)
        {
            case YamlScalar scalar:
                char quote = scalar.IsQuoted ? '"' : '\'';
                lines.Add(text.Append(quote).Append(scalar.Text).Append(quote).Append('@').Append(scalar.Line).ToString());
                break;
            case YamlEmpty empty:
                lines.Add(text.Append("empty@").Append(empty.Line).ToString());
                break;
            case YamlSequence sequence:
                lines.Add(text.Append("list@").Append(sequence.Line).ToString());
                sequence.Items.ToList().ForEach(item => Describe(item, indent + "  ", string.Empty, lines));
                break;
            case YamlMapping mapping:
                lines.Add(text.Append("map@").Append(mapping.Line).ToString());
                mapping.Entries.ToList().ForEach(entry => Describe(entry.Value, indent + "  ", $"{entry.Key}@{entry.Line}: ", lines));
                break;
            default:
                throw new InvalidOperationException(node.GetType().Name);
        }
    }
}
