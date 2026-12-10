// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The web engine's settings. Registered in the desktop's Registration.Register and read through <see cref="ISettings"/>
/// at use.
/// </summary>
internal static class WebEngineSettings
{
    private const string GpuProcessName = "webengine.gpuProcess";
    private const string InProcessText = "in-process";
    private const string OwnProcessText = "own-process";

    /// <summary>
    /// Gets where the web engine's graphics (GPU) process runs: as its own process by default, as the forced graphics crash
    /// test runs it, or inside Denice's own process. Accepted on the command line as <c>--webengine.gpuProcess</c>.
    /// </summary>
    internal static Setting<GpuProcess> GpuProcess { get; } = new(
        GpuProcessName,
        "Where the web engine's graphics (GPU) process runs: inside Denice's own process, or as its own process.",
        Settings.GpuProcess.OwnProcess,
        text => text switch
        {
            InProcessText => new Ok<GpuProcess>(Settings.GpuProcess.InProcess),
            OwnProcessText => new Ok<GpuProcess>(Settings.GpuProcess.OwnProcess),
            _ => SettingText.Refuse<GpuProcess>(GpuProcessName, text, $"{InProcessText} or {OwnProcessText}"),
        },
        value => value == Settings.GpuProcess.InProcess ? InProcessText : OwnProcessText,
        SettingTakesEffect.NextStart,
        saved: true,
        commandLine: true);
}
