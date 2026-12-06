// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Denice.Engine.Messages;

/// <summary>A message body to and from JSON through its contract: the one place the core checks a body against its schema.</summary>
internal static class MessageJson
{
    /// <summary>Writes a value as a JSON object.</summary>
    /// <typeparam name="T">The value's type.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="contract">Its contract.</param>
    /// <returns>The JSON object.</returns>
    internal static JsonObject Write<T>(T value, JsonTypeInfo<T> contract)
    {
        ArgumentNullException.ThrowIfNull(value);
        return JsonSerializer.SerializeToNode(value, contract) as JsonObject
            ?? throw new InvalidOperationException($"{typeof(T).Name} did not write a JSON object.");
    }

    /// <summary>Reads a JSON object as a value: a missing required field, an unknown field or a field of the wrong type is refused.</summary>
    /// <typeparam name="T">The value's type.</typeparam>
    /// <param name="json">The JSON object.</param>
    /// <param name="contract">The value's contract.</param>
    /// <param name="what">The message (or reply) the object is, for the error.</param>
    /// <returns>The value.</returns>
    /// <exception cref="MessageException">The object does not match the contract (<see cref="MessageFaults.BadBody"/>).</exception>
    internal static T Read<T>(JsonObject json, JsonTypeInfo<T> contract, string what)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return json.Deserialize(contract) ?? throw new MessageException(MessageFaults.BadBody, $"The {what} body is null.");
        }
        catch (JsonException error)
        {
            throw new MessageException(MessageFaults.BadBody, $"The {what} body does not match its schema: {error.Message}");
        }
        catch (ArgumentException error)
        {
            // A body type's constructor refuses values its schema cannot express (CardFact: a value or a reason, not both).
            throw new MessageException(MessageFaults.BadBody, $"The {what} body is not valid: {error.Message}");
        }
    }
}
