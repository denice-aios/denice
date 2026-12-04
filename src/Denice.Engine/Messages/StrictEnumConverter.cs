// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Denice.Engine.Messages;

/// <summary>
/// An enum on the channel as its one wire name: its member name in camelCase (<c>Os</c> is <c>"os"</c>), unless the
/// member names another (<see cref="JsonStringEnumMemberNameAttribute"/>). A number, or a name the enum does not
/// declare, is refused. The camelCase rule lets a contract enum outside the channel, such as one in
/// <c>Denice.Abstractions.Contracts</c>, travel on it without serializer attributes.
/// </summary>
/// <typeparam name="TEnum">The enum.</typeparam>
public sealed class StrictEnumConverter<TEnum> : JsonStringEnumConverter<TEnum>
    where TEnum : struct, Enum
{
    /// <summary>Initializes a new instance of the <see cref="StrictEnumConverter{TEnum}"/> class.</summary>
    public StrictEnumConverter()
        : base(namingPolicy: JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    {
    }
}
