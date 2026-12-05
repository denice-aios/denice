// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace Denice.Engine.Messages;

/// <summary>
/// Every message a core↔screen channel carries, each name once. The core sends it to the screen in its welcome, so the
/// screen checks every body against the same schemas the core reads and writes through.
/// </summary>
public sealed class MessageCatalogue
{
    private readonly Dictionary<string, MessageType> _byName;

    private MessageCatalogue(Dictionary<string, MessageType> byName, IReadOnlyList<MessageType> messages)
    {
        _byName = byName;
        Messages = messages;
    }

    /// <summary>Gets the messages, in declaration order.</summary>
    public IReadOnlyList<MessageType> Messages { get; }

    /// <summary>Creates a catalogue.</summary>
    /// <param name="messages">The messages.</param>
    /// <returns>The catalogue.</returns>
    /// <exception cref="ArgumentException">Two messages share a name.</exception>
    public static MessageCatalogue Create(IEnumerable<MessageType> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        List<MessageType> list = [.. messages];
        var byName = new Dictionary<string, MessageType>(StringComparer.Ordinal);
        foreach (MessageType message in list)
        {
            if (message is null)
            {
                throw new ArgumentException("A catalogue's messages are never null.", nameof(messages));
            }

            if (!byName.TryAdd(message.Name, message))
            {
                throw new ArgumentException($"Two messages are named {message.Name}.", nameof(messages));
            }
        }

        return new MessageCatalogue(byName, list);
    }

    /// <summary>Gets a value indicating whether the catalogue declares this exact message.</summary>
    /// <param name="message">The message.</param>
    /// <returns>Whether it is declared here.</returns>
    internal bool Contains(MessageType message) => _byName.TryGetValue(message.Name, out MessageType? found) && ReferenceEquals(found, message);

    /// <summary>Finds the message of a name, coming from a side as a kind.</summary>
    /// <param name="name">The name.</param>
    /// <param name="from">The side it must come from.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="message">The message, when there is one.</param>
    /// <returns>Whether there is one.</returns>
    internal bool TryFind(string name, MessageSide from, MessageKind kind, [NotNullWhen(true)] out MessageType? message) =>
        _byName.TryGetValue(name, out message) && message.From == from && message.Kind == kind;

    /// <summary>Describes the catalogue for the welcome: the protocol version and each message's description.</summary>
    /// <returns>The welcome's body.</returns>
    internal JsonObject Describe() => new()
    {
        ["protocol"] = ScreenProtocol.Version,
        ["messages"] = new JsonArray([.. Messages.Select(message => message.Describe())]),
    };
}
