// Copyright (c) Denice.ai. All rights reserved.

using System.Net.WebSockets;

namespace Denice.Engine;

/// <summary>
/// Makes the connection over one accepted WebSocket. Registered in the lookup, so the server calls
/// <c>ServiceLookup.Get&lt;ApplicationConnectionMaker&gt;()(socket)</c> for each socket it accepts.
/// </summary>
/// <param name="socket">The accepted socket, owned by the request.</param>
/// <returns>The connection, which serves one endpoint and is disposed when it ends.</returns>
internal delegate WebSocketApplicationConnection ApplicationConnectionMaker(WebSocket socket);
