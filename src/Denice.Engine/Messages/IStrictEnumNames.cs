// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>
/// An enum's wire names from its <see cref="StrictEnumConverter{TEnum}"/>, in value order (the order of
/// <see cref="Enum.GetValues{TEnum}"/>): what the channel's JSON Schema lists as the enum's allowed values, so the
/// schema and the converter share one table.
/// </summary>
public interface IStrictEnumNames
{
    /// <summary>Gets the wire names, one per member, in value order.</summary>
    IReadOnlyList<string> Names { get; }
}
