// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Scripting.Values;
using Denice.Yaml;

namespace Denice.Scripting.Script;

/// <summary>
/// Gate 2 (Shape): turns the YAML nodes into the language's nodes. A script is <c>language: denice-script/1</c>, an
/// optional <c>settings</c> mapping of setting names to scalar values, an optional <c>features</c> list of the GitHub
/// issue numbers of the Features it demonstrates (read by CI's recording check, not by the run), and a <c>run</c> list; each step is one command (<c>call</c>, <c>end</c>, <c>if</c>, <c>switch</c>, <c>for-each</c>,
/// <c>while</c>) with its own fields. Every key in a mapping is different; repeats are list items.
/// </summary>
internal static class ScriptShape
{
    /// <summary>The language and version a script names on its first line.</summary>
    internal const string Language = "denice-script/1";

    private static readonly string[] Commands = ["call", "end", "if", "switch", "for-each", "while"];

    /// <summary>Reads a script's YAML.</summary>
    /// <param name="root">The document's root node.</param>
    /// <returns>The script.</returns>
    /// <exception cref="ScriptException">The YAML is not the language's shape; the message names the line.</exception>
    internal static ScriptDocument Read(YamlNode root)
    {
        if (root is not YamlMapping script)
        {
            throw ScriptFields.Shape(root.Line, $"A script is a mapping that starts with language: {Language}.");
        }

        ScriptFields fields = ScriptFields.Of(script, "A script", script.Line, ["language", "run"], ["settings", "features"]);
        YamlEntry language = fields.Required("language");
        if (language.Value is not YamlScalar { Text: Language })
        {
            string named = language.Value switch
            {
                YamlScalar scalar => scalar.Text,
                YamlSequence => "a list",
                YamlMapping => "a mapping",
                _ => "empty",
            };
            throw ScriptFields.Shape(language.Line, $"language is {Language}, not {named}.");
        }

        CheckFeatures(fields.Optional("features"));
        YamlEntry run = fields.Required("run");
        return new ScriptDocument(Settings(fields.Optional("settings")), Steps(run), run.Value.LastLine);
    }

    // settings: name: value pairs, each value one scalar; a plain null is null. A name with no value is refused: null is
    // written as null. The names and values are checked against the setting declarations when the run's settings load.
    private static IReadOnlyList<ScriptSetting> Settings(YamlEntry? field)
    {
        if (field is null)
        {
            return [];
        }

        if (field.Value is not YamlMapping settings)
        {
            throw ScriptFields.Shape(field.Line, "settings holds setting: value pairs, like settings: { browser.debugPort: 9222 }.");
        }

        return [.. settings.Entries.Select(entry => entry.Value switch
        {
            YamlScalar scalar => new ScriptSetting(entry.Line, entry.Key, scalar.Value),
            YamlEmpty => throw ScriptFields.Shape(entry.Line, $"{entry.Key} has no value; write null for null."),
            _ => throw ScriptFields.Shape(entry.Line, $"{entry.Key} takes one value, not a list or a mapping."),
        })];
    }

    // features: [ 410, 431 ]: the issue numbers of the Features a recording of this script demonstrates. The run does not
    // use them; eng/write-diagnostics-sidecar.sh copies them into the recording's identity for CI's recording check.
    private static void CheckFeatures(YamlEntry? field)
    {
        if (field is null)
        {
            return;
        }

        bool numbers = field.Value is YamlSequence list && list.Items.All(item =>
            item is YamlScalar scalar
            && int.TryParse(scalar.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && number > 0);
        if (!numbers)
        {
            throw ScriptFields.Shape(field.Line, "features lists the issue numbers of the Features the script demonstrates, like features: [ 410 ].");
        }
    }

    // A field that holds a list of steps, at least one.
    private static IReadOnlyList<ScriptStep> Steps(YamlEntry field) =>
        field.Value is YamlSequence { Items.Count: > 0 } list
            ? [.. list.Items.Select(Step)]
            : throw ScriptFields.Shape(field.Line, $"{field.Key} is a list of steps, each on its own '- ' line.");

    // A field that may hold a list of steps; empty when the part does not have it.
    private static IReadOnlyList<ScriptStep> OptionalSteps(YamlEntry? field) => field is null ? [] : Steps(field);

    private static ScriptStep Step(YamlNode item)
    {
        if (item is not YamlMapping { Entries: [YamlEntry command] })
        {
            throw ScriptFields.Shape(item.Line, $"A step is one command on its own '- ' line: {Words.Or(Commands)}.");
        }

        return command.Key switch
        {
            "call" => Call(command),
            "end" => command.Value is YamlEmpty ? new EndStep(command.Line) : throw ScriptFields.Shape(command.Line, "end takes nothing."),
            "if" => If(command),
            "switch" => Switch(command),
            "for-each" => ForEach(command),
            "while" => While(command),
            _ => throw ScriptFields.Shape(command.Line, $"{command.Key} is not a command. A command is {Words.Or(Commands)}."),
        };
    }

    private static CallStep Call(YamlEntry command)
    {
        ScriptFields fields = ScriptFields.Of(command.Value, "call", command.Line, ["action"], ["with"]);
        YamlEntry action = fields.Required("action");
        if (action.Value is not YamlScalar { IsQuoted: false } name || !name.Text.Split('.').All(ValueShape.IsName))
        {
            throw ScriptFields.Shape(action.Line, "action names an action, like action: diagnostics.show.");
        }

        return new CallStep(command.Line, name.Text, action.Line, Arguments(fields.Optional("with")));
    }

    // with: name: literal pairs, such as { card: os }. A literal is a scalar, or a list or mapping of literals, read as
    // data (a list, a record), never as a value to work out; each part's line is kept by its YAML path for the action's
    // reader.
    private static IReadOnlyList<CallArgument> Arguments(YamlEntry? with)
    {
        if (with is null)
        {
            return [];
        }

        if (with.Value is not YamlMapping arguments)
        {
            throw ScriptFields.Shape(with.Line, "with holds name: value pairs, like with: { card: os }.");
        }

        return [.. arguments.Entries.Select(argument =>
        {
            var lines = new Dictionary<string, int>(StringComparer.Ordinal);
            return new CallArgument(argument.Line, argument.Key, Literal(argument.Value, argument.Key, argument.Line, lines), lines);
        })];
    }

    // A literal of an argument at its YAML path: a scalar, or a list or mapping of literals, each part's line kept.
    private static ScriptValue Literal(YamlNode node, string path, int line, Dictionary<string, int> lines)
    {
        lines[path] = line;
        return node switch
        {
            YamlScalar scalar => ValueShape.Literal(scalar).Value,
            YamlSequence list => ScriptValue.List(list.Items.Select((item, index) => Literal(item, $"{path}[{index}]", item.Line, lines))),
            YamlMapping record => ScriptValue.Record(record.Entries.Select(entry => KeyValuePair.Create(entry.Key, Literal(entry.Value, $"{path}.{entry.Key}", entry.Line, lines)))),
            _ => throw ScriptFields.Shape(line, $"{path} needs a value."),
        };
    }

    private static IfStep If(YamlEntry command)
    {
        ScriptFields fields = ScriptFields.Of(command.Value, "if", command.Line, ["test", "then"], ["else"]);
        return new IfStep(command.Line, ValueShape.Of(fields.Required("test")), Steps(fields.Required("then")), OptionalSteps(fields.Optional("else")));
    }

    private static SwitchStep Switch(YamlEntry command)
    {
        ScriptFields fields = ScriptFields.Of(command.Value, "switch", command.Line, ["on", "cases"], ["default"]);
        YamlEntry cases = fields.Required("cases");
        if (cases.Value is not YamlSequence { Items.Count: > 0 } list)
        {
            throw ScriptFields.Shape(cases.Line, "cases is a list of cases, each - match: [ … ] with do: [ … ].");
        }

        return new SwitchStep(command.Line, ValueShape.Of(fields.Required("on")), [.. list.Items.Select(Case)], OptionalSteps(fields.Optional("default")));
    }

    private static ScriptCase Case(YamlNode item)
    {
        ScriptFields fields = ScriptFields.Of(item, "A case", item.Line, ["match", "do"], []);
        YamlEntry match = fields.Required("match");
        if (match.Value is not YamlSequence { Items.Count: > 0 } literals || !literals.Items.All(literal => literal is YamlScalar))
        {
            throw ScriptFields.Shape(match.Line, "match is a list of literals, like match: [ macos ].");
        }

        return new ScriptCase(item.Line, [.. literals.Items.Cast<YamlScalar>().Select(ValueShape.Literal)], Steps(fields.Required("do")));
    }

    private static ForEachStep ForEach(YamlEntry command)
    {
        ScriptFields fields = ScriptFields.Of(command.Value, "for-each", command.Line, ["in", "as", "do"], []);
        YamlEntry name = fields.Required("as");
        return name.Value is YamlScalar { IsQuoted: false } item && ValueShape.IsName(item.Text)
            ? new ForEachStep(command.Line, ValueShape.Of(fields.Required("in")), item.Text, name.Line, Steps(fields.Required("do")))
            : throw ScriptFields.Shape(name.Line, "as names the item, like as: gpu.");
    }

    private static WhileStep While(YamlEntry command)
    {
        ScriptFields fields = ScriptFields.Of(command.Value, "while", command.Line, ["test", "do"], []);
        return new WhileStep(command.Line, ValueShape.Of(fields.Required("test")), Steps(fields.Required("do")));
    }
}
