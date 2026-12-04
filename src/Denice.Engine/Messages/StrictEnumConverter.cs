// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Serialization;

namespace Denice.Engine.Messages;

/// <summary>
/// An enum on the channel as its one wire name (<see cref="JsonStringEnumMemberNameAttribute"/>): a number, or a name the
/// enum does not declare, is refused.
/// </summary>
/// <typeparam name="TEnum">The enum.</typeparam>
public sealed class StrictEnumConverter<TEnum> : JsonStringEnumConverter<TEnum>
    where TEnum : struct, Enum
{
    /// <summary>Initializes a new instance of the <see cref="StrictEnumConverter{TEnum}"/> class.</summary>
    public StrictEnumConverter()
        : base(namingPolicy: null, allowIntegerValues: false)
    {
    }
}
