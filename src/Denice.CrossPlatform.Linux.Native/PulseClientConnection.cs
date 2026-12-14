// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>DENICE's own server connection as <see cref="IPulseClient.Connect"/> hands it out.</summary>
/// <param name="Value">The connection.</param>
internal sealed record PulseClientConnection(PulseConnection Value) : Handle<PulseConnection>(Value);
