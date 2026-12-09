// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.TestHelpers;

/// <summary>
/// The settings Denice ships with, as the tests that start the browser or a desktop run pass them, so those tests run
/// Denice as its users get it. One place, so no test drifts from what ships.
/// </summary>
public static class ShippedSettings
{
    /// <summary>
    /// Whether the web engine's graphics run as their own process: they do (<c>webengine.gpuProcess: own-process</c>, the
    /// default). SettingsFileTests holds this to the default the settings read.
    /// </summary>
    public const bool WebEngineGpuOwnProcess = true;
}
