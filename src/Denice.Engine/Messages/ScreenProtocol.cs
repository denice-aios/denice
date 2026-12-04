// Copyright (c) Denice.ai. All rights reserved.

using Denice.Engine.Diagnostics;

namespace Denice.Engine.Messages;

/// <summary>
/// The core↔screen protocol: its version and its one catalogue, every topic's messages. The page and the core always come
/// from the same build; the version guards against a page from another build. A message whose body changes is changed
/// on both sides in the same build; one whose meaning changes gets a new name.
/// </summary>
public static class ScreenProtocol
{
    /// <summary>The protocol version every envelope carries as <c>v</c>.</summary>
    public const int Version = 1;

    /// <summary>Gets every message the screen channel carries.</summary>
    public static MessageCatalogue Catalogue { get; } = MessageCatalogue.Create(DiagnosticsMessages.All);
}
