// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Denice.Engine.Messages;

/// <summary>
/// An enum on the channel as its one wire name: its member name in camelCase (<c>Os</c> is <c>"os"</c>), both ways.
/// Reading is strict: exactly a declared wire name is accepted, so another casing (<c>"Os"</c>, <c>"OS"</c>), a comma
/// list (<c>"os, cpu"</c>), a number, an empty string or a name the enum does not declare is refused. The name table is
/// built once per enum and is the one source of its names: the reader, the writer and the exported schema
/// (<see cref="IStrictEnumNames"/>) all take them from it. The rule needs no serializer attributes, so a contract enum
/// outside the channel, such as one in <c>Denice.Abstractions.Contracts</c>, travels on it as it is.
/// </summary>
/// <typeparam name="TEnum">The enum.</typeparam>
public sealed class StrictEnumConverter<TEnum> : JsonConverter<TEnum>, IStrictEnumNames
    where TEnum : struct, Enum
{
    private static readonly TEnum[] Members = Enum.GetValues<TEnum>();

    private static readonly string[] WireNames = [.. Members.Select(member => JsonNamingPolicy.CamelCase.ConvertName(member.ToString()))];

    private static readonly FrozenDictionary<TEnum, string> NameOf = Members.Zip(WireNames).ToFrozenDictionary(pair => pair.First, pair => pair.Second);

    private static readonly FrozenDictionary<string, TEnum> MemberOf = WireNames.Zip(Members).ToFrozenDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="StrictEnumConverter{TEnum}"/> class. Only the channel's JSON context
    /// makes it, from its converter list.
    /// </summary>
    internal StrictEnumConverter()
    {
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names => WireNames;

    /// <inheritdoc/>
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"A {typeof(TEnum).Name} is one of {Choices()}, not a JSON {reader.TokenType}.");
        }

        string name = reader.GetString()!;
        return MemberOf.TryGetValue(name, out TEnum member)
            ? member
            : throw new JsonException($"A {typeof(TEnum).Name} is one of {Choices()}, not \"{name}\".");
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(NameOf.TryGetValue(value, out string? name)
            ? name
            : throw new JsonException($"{value} is not a declared {typeof(TEnum).Name}, so it has no wire name."));
    }

    /// <summary>Gets a member's one wire name, as the channel writes it.</summary>
    /// <param name="value">A declared member.</param>
    /// <returns>The wire name, such as <c>os</c>.</returns>
    internal static string WireName(TEnum value) => NameOf[value];

    private static string Choices() => string.Join(", ", WireNames.Select(name => $"\"{name}\""));
}
