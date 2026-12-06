// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Denice.Engine.Messages;

/// <summary>
/// One message of the core↔screen channel, declared once in C#: its name (<c>topic.action</c>, lower-case words joined
/// by dots), the side it comes from, whether it is an event or a request, and its body's type (and a request's reply
/// type). The body's JSON contract is the schema both sides check: the core reads and writes the typed body through it,
/// and the screen receives it as JSON Schema in the welcome and checks every body against it. An event the core sends
/// may be retained: the channel keeps its last body and sends it to each screen that connects later, so a page that
/// loads mid-run draws the current state.
/// </summary>
public abstract class MessageType
{
    private static readonly JsonSchemaExporterOptions SchemaOptions = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = StrictEnumSchema.ListNames,
    };

    /// <summary>Initializes a new instance of the <see cref="MessageType"/> class.</summary>
    /// <param name="name">The name.</param>
    /// <param name="from">The side it comes from.</param>
    /// <param name="kind">Event or request.</param>
    /// <param name="retained">Whether the channel keeps its last body.</param>
    /// <param name="body">The body's JSON contract.</param>
    /// <param name="reply">A request's reply's JSON contract; null for an event.</param>
    private protected MessageType(string name, MessageSide from, MessageKind kind, bool retained, JsonTypeInfo body, JsonTypeInfo? reply)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(body);
        if (!IsName(name))
        {
            throw new ArgumentException($"A message's name is lower-case words joined by dots, such as diagnostics.show, not '{name}'.", nameof(name));
        }

        if (retained && (from != MessageSide.Core || kind != MessageKind.Event))
        {
            throw new ArgumentException($"Only an event the core sends can be retained, not {name}.", nameof(retained));
        }

        RequireObject(name, body);
        if (reply is not null)
        {
            RequireObject(name, reply);
        }

        Name = name;
        From = from;
        Kind = kind;
        Retained = retained;
        BodyInfo = body;
        ReplyInfo = reply;
    }

    /// <summary>Gets the message's name.</summary>
    public string Name { get; }

    /// <summary>Gets the side the message comes from.</summary>
    public MessageSide From { get; }

    /// <summary>Gets whether the message is an <see cref="MessageKind.Event"/> or a <see cref="MessageKind.Request"/>.</summary>
    public MessageKind Kind { get; }

    /// <summary>Gets a value indicating whether the channel keeps the event's last body for screens that connect later.</summary>
    public bool Retained { get; }

    /// <summary>Gets the body's JSON contract.</summary>
    internal JsonTypeInfo BodyInfo { get; }

    /// <summary>Gets a request's reply's JSON contract; null for an event.</summary>
    internal JsonTypeInfo? ReplyInfo { get; }

    /// <summary>Declares an event.</summary>
    /// <typeparam name="TBody">The body's type.</typeparam>
    /// <param name="name">The name.</param>
    /// <param name="from">The side that sends it.</param>
    /// <param name="body">The body's JSON contract, from <see cref="ScreenJson"/>.</param>
    /// <param name="retained">Whether the channel keeps its last body for screens that connect later (core events only).</param>
    /// <returns>The event.</returns>
    internal static EventMessage<TBody> Event<TBody>(string name, MessageSide from, JsonTypeInfo<TBody> body, bool retained) => new(name, from, body, retained);

    /// <summary>Declares a request.</summary>
    /// <typeparam name="TBody">The body's type.</typeparam>
    /// <typeparam name="TReply">The reply's type.</typeparam>
    /// <param name="name">The name.</param>
    /// <param name="from">The side that asks.</param>
    /// <param name="body">The body's JSON contract, from <see cref="ScreenJson"/>.</param>
    /// <param name="reply">The reply's JSON contract, from <see cref="ScreenJson"/>.</param>
    /// <returns>The request.</returns>
    internal static RequestMessage<TBody, TReply> Request<TBody, TReply>(string name, MessageSide from, JsonTypeInfo<TBody> body, JsonTypeInfo<TReply> reply) => new(name, from, body, reply);

    /// <summary>Describes the message for the screen: its name, side, kind, retention and its body's (and reply's) JSON Schema.</summary>
    /// <returns>The description.</returns>
    internal JsonObject Describe()
    {
        var description = new JsonObject
        {
            ["name"] = Name,
            ["from"] = JsonSerializer.SerializeToNode(From, ScreenJson.Default.MessageSide),
            ["kind"] = JsonSerializer.SerializeToNode(Kind, ScreenJson.Default.MessageKind),
            ["retained"] = Retained,
            ["body"] = BodyInfo.GetJsonSchemaAsNode(SchemaOptions),
        };
        if (ReplyInfo is not null)
        {
            description["reply"] = ReplyInfo.GetJsonSchemaAsNode(SchemaOptions);
        }

        return description;
    }

    private static bool IsName(string name)
    {
        string[] words = name.Split('.');
        return words.Length >= 2 && words.All(word => word.Length > 0 && word.All(char.IsAsciiLetterLower));
    }

    private static void RequireObject(string name, JsonTypeInfo contract)
    {
        if (contract.Kind != JsonTypeInfoKind.Object)
        {
            throw new ArgumentException($"A message's body and reply are JSON objects; {name} declares {contract.Type.Name}.", nameof(contract));
        }

        RequireNullableOptional(name, contract, []);
    }

    /// <summary>
    /// Holds a contract, and every contract inside it, to the channel's rule that a field which can be null is optional:
    /// <see cref="ScreenJson"/> leaves a null field out, so the schema must not require it and the reader must accept it
    /// missing. A constructor parameter that can be null therefore needs a default of null.
    /// </summary>
    private static void RequireNullableOptional(string name, JsonTypeInfo contract, HashSet<Type> seen)
    {
        if (!seen.Add(contract.Type))
        {
            return;
        }

        if (contract.ElementType is { } element)
        {
            RequireNullableOptional(name, contract.Options.GetTypeInfo(element), seen);
        }

        foreach (JsonPropertyInfo property in contract.Properties)
        {
            if (property.IsRequired && property.IsGetNullable)
            {
                throw new ArgumentException($"{name}: {contract.Type.Name}.{property.Name} can be null, which leaves it out of the JSON, so it cannot be required; give it a default of null.", nameof(contract));
            }

            RequireNullableOptional(name, contract.Options.GetTypeInfo(property.PropertyType), seen);
        }
    }
}
