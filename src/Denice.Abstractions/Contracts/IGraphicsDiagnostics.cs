// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The crash and wait of the web engine's graphics (GPU) process (<c>webengine.graphics</c>): the crash is the existing
/// request (<see cref="IGraphicsCrashTrigger"/>); the wait observes the existing Up definition and the page-input check
/// after it.
/// </summary>
public interface IGraphicsDiagnostics : IComponentDiagnostics
{
}
