// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Denice.Engine.Messages;

/// <summary>
/// The JSON Schema of an enum that travels as its wire name (<see cref="StrictEnumConverter{TEnum}"/>): <c>enum</c>
/// lists the converter's own names (<see cref="IStrictEnumNames"/>), and null as well for a nullable enum. The schema
/// exporter cannot see into a custom converter, so it leaves such a field open, and leaves out a list's <c>items</c>
/// altogether; this puts the names back on each field and each list of the object the exporter hands it.
/// </summary>
internal static class StrictEnumSchema
{
    /// <summary>The exporter's transform: lists the wire names on each enum field of an object and on a list of enums.</summary>
    /// <param name="context">The type the schema describes.</param>
    /// <param name="schema">The schema the exporter made.</param>
    /// <returns>The schema, with its enums' names listed.</returns>
    internal static JsonNode ListNames(JsonSchemaExporterContext context, JsonNode schema)
    {
        JsonTypeInfo contract = context.TypeInfo;
        if (schema is not JsonObject node)
        {
            return schema;
        }

        if (contract.Kind == JsonTypeInfoKind.Enumerable && contract.ElementType is { } element && Names(contract.Options, element) is { } items)
        {
            node["items"] = Merge(items, node["items"]);
        }

        if (node["properties"] is JsonObject properties)
        {
            foreach (JsonPropertyInfo property in contract.Properties)
            {
                if (properties.ContainsKey(property.Name) && Names(contract.Options, property.PropertyType) is { } names)
                {
                    properties[property.Name] = Merge(names, properties[property.Name]);
                }
            }
        }

        return node;
    }

    /// <summary>The <c>enum</c> keyword for a strict enum or a nullable one; null for any other type.</summary>
    private static JsonArray? Names(JsonSerializerOptions options, Type type)
    {
        Type? underlying = Nullable.GetUnderlyingType(type);
        if (options.GetConverter(underlying ?? type) is not IStrictEnumNames wire)
        {
            return null;
        }

        JsonArray names = [.. wire.Names.Select(name => (JsonNode?)name)];
        if (underlying is not null)
        {
            names.Add(null);
        }

        return names;
    }

    /// <summary>The enum's names first, then whatever else the exporter said of the field (such as its default).</summary>
    private static JsonObject Merge(JsonArray names, JsonNode? exported)
    {
        var schema = new JsonObject { ["enum"] = names };
        if (exported is JsonObject keywords)
        {
            foreach ((string keyword, JsonNode? value) in keywords)
            {
                if (!string.Equals(keyword, "enum", StringComparison.Ordinal))
                {
                    schema[keyword] = value?.DeepClone();
                }
            }
        }

        return schema;
    }
}
