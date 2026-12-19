// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;

namespace Denice.Scripting.Actions;

/// <summary>What the <c>webengine.graphics.crash</c> action does (<see cref="WebEngineGraphicsActions"/>).</summary>
internal interface IWebEngineGraphicsActions
{
    /// <summary>Forces a crash of the web engine's graphics (GPU) process, unless the run is stopping.</summary>
    /// <param name="stopping">The run's stop token.</param>
    void Crash(CancellationToken stopping);
}
