// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>Opens the Windows desktop window (<see cref="WindowsDesktopWindow"/>); registered in Windows's
/// <c>PlatformServices.Register</c>.</summary>
/// <param name="width">The initial client width.</param>
/// <param name="height">The initial client height.</param>
/// <param name="graphics">Records the window procedure's failures for the run loop.</param>
/// <param name="copyTimeout">How long a borrowed browser GPU copy may stay pending.</param>
/// <returns>The window, owned by the caller.</returns>
internal delegate IDesktopWindow DesktopWindowMaker(int width, int height, ICallbackFailures graphics, TimeSpan copyTimeout);
