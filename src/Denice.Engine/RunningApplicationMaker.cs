// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.AspNetCore.Builder;

namespace Denice.Engine;

/// <summary>
/// Makes one running server attempt over its started application. Registered in the lookup, so the server's start calls
/// <c>ServiceLookup.Get&lt;RunningApplicationMaker&gt;()(application)</c>.
/// </summary>
/// <param name="application">The started application, which the attempt stops and disposes.</param>
/// <returns>The running attempt.</returns>
internal delegate IRunningApplication RunningApplicationMaker(WebApplication application);
