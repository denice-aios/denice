// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Denice.Tests;

/// <summary>
/// The screen's body check (Screen/channel.js, <c>check</c>) in C#, rule for rule: type, enum, required,
/// properties and additionalProperties, items and local $ref. A body the core writes passes here exactly when the page
/// would hand it on, so the tests hold every catalogue body to the check the screen applies.
/// </summary>
internal static class ScreenSchemaCheck
{
    /// <summary>The first way a value breaks a schema, in words, or null when it matches.</summary>
    /// <param name="schema">The schema, as the welcome carries it.</param>
    /// <param name="value">The value.</param>
    /// <param name="at">Where the value is, for the words.</param>
    /// <returns>What is broken, or null.</returns>
    internal static string? Check(JsonNode schema, JsonNode? value, string at) => Check(schema, value, at, schema);

    private static string? Check(JsonNode schema, JsonNode? value, string at, JsonNode root)
    {
        if (schema is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            return flag.GetValue<bool>() ? null : at + " is not allowed";
        }

        JsonObject rules = schema.AsObject();
        if (rules["$ref"] is { } reference)
        {
            return Check(Resolve(root, (string)reference!), value, at, root);
        }

        string[] types = rules["type"] switch
        {
            JsonArray many => [.. many.Select(type => (string)type!)],
            JsonValue one => [one.GetValue<string>()],
            _ => [],
        };
        if (types.Length > 0 && !types.Any(type => Is(type, value)))
        {
            return at + " must be " + string.Join(" or ", types);
        }

        if (rules["enum"] is JsonArray allowed && !allowed.Any(option => JsonNode.DeepEquals(option, value)))
        {
            return at + " must be one of " + string.Join(", ", allowed.Select(option => option?.ToJsonString() ?? "null"));
        }

        return value switch
        {
            JsonObject fields => CheckFields(rules, fields, at, root),
            JsonArray items when rules["items"] is { } item => items.Select((entry, index) => Check(item, entry, at + "[" + index + "]", root)).FirstOrDefault(broken => broken is not null),
            _ => null,
        };
    }

    private static string? CheckFields(JsonObject rules, JsonObject fields, string at, JsonNode root)
    {
        foreach (JsonNode? required in rules["required"]?.AsArray() ?? [])
        {
            if (!fields.ContainsKey((string)required!))
            {
                return at + "." + (string)required! + " is missing";
            }
        }

        JsonObject? properties = rules["properties"]?.AsObject();
        foreach ((string key, JsonNode? field) in fields)
        {
            JsonNode? sub = properties is not null && properties.TryGetPropertyValue(key, out JsonNode? declared) ? declared : rules["additionalProperties"];
            if (sub is not null && Check(sub, field, at + "." + key, root) is { } broken)
            {
                return broken;
            }
        }

        return null;
    }

    private static bool Is(string type, JsonNode? value) => type switch
    {
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => value?.GetValueKind() == JsonValueKind.String,
        "boolean" => value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "integer" => value?.GetValueKind() == JsonValueKind.Number && double.IsInteger(double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture)),
        "number" => value?.GetValueKind() == JsonValueKind.Number,
        "null" => value is null,
        _ => throw new ArgumentException("The screen does not check the type " + type + ".", nameof(type)),
    };

    private static JsonNode Resolve(JsonNode root, string reference)
    {
        if (string.Equals(reference, "#", StringComparison.Ordinal))
        {
            return root;
        }

        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            throw new ArgumentException("The screen resolves only local references, not " + reference + ".", nameof(reference));
        }

        return reference[2..].Split('/')
            .Select(part => part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal))
            .Aggregate(root, (node, part) => node[part]!);
    }
}
