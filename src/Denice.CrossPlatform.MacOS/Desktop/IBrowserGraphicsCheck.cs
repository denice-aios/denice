// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// Refuses to start the browser on a Mac whose graphics Chromium's Metal renderer (ANGLE) refuses, with one clear error
/// before CEF would end the process (<see cref="BrowserGraphicsCheck"/>).
/// </summary>
internal interface IBrowserGraphicsCheck
{
    /// <summary>
    /// Throws when Chromium's Metal renderer would refuse this Mac's graphics; returns without effect otherwise. The machine
    /// model comes from the platform's system information and the Metal device from the renderer probe.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">The reason, naming the machine model and GPU, for the user.</exception>
    void EnsureSupported();
}
