// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Messages;

/// <summary>
/// Makes a screen channel's application server WebSocket endpoint "screen" for one run. Registered in the lookup, so the
/// channel calls <c>ServiceLookup.Get&lt;ScreenEndpointMaker&gt;()(channel, token)</c>.
/// </summary>
/// <param name="channel">The screen channel each accepted connection goes to.</param>
/// <param name="token">The run's secret.</param>
/// <returns>The endpoint.</returns>
internal delegate IApplicationEndpoint ScreenEndpointMaker(ScreenChannel channel, string token);
