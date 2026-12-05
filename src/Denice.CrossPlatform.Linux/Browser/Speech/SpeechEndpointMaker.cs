// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Makes the bridge's WebSocket endpoint "speech" for one run.</summary>
/// <param name="bridge">The run's bridge.</param>
/// <param name="token">The run's secret, which the extension reads from the application page.</param>
/// <returns>The endpoint, which allows only the pinned extension's origin.</returns>
internal delegate IApplicationEndpoint SpeechEndpointMaker(SpeechBridge bridge, string token);
