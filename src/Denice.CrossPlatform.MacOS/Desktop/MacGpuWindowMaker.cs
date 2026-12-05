// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// Opens the macOS GPU window on screen (<see cref="MacGpuWindow"/>), after the Cocoa application has started; registered,
/// so the window is made only in Register.
/// </summary>
/// <returns>The window.</returns>
internal delegate IDesktopWindow MacGpuWindowMaker();
