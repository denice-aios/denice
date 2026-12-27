// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Settings;

/// <summary>
/// The embedded browser's setting, its optional localhost debugging port (read through <see cref="ISettings"/> at use),
/// and its fixed behavior: the cache profile folder and how long a borrowed browser GPU frame copy may stay pending.
/// </summary>
public static class BrowserSettings
{
    private const string DebugPortName = "browser.debugPort";
    private const string DebugPortAllowed = "0 to disable, or a port from 1024 to 65535";

    /// <summary>The browser cache profile's folder name, under the user data folder's <c>Browser</c> folder.</summary>
    private const string ProfileName = "default";

    /// <summary>
    /// Gets how long a borrowed browser GPU frame copy may stay pending before the browser compositor ends the process:
    /// a fixed 10 seconds.
    /// </summary>
    public static TimeSpan GpuCopyTimeout { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Gets the optional localhost browser debugging port; zero turns debugging off.</summary>
    internal static Setting<int> DebugPort { get; } = new(
        name: DebugPortName,
        description: "Browser debugging port; zero disables it.",
        defaultValue: 0,
        parseNonNull: ParseDebugPortInteger,
        formatNonNull: Setting.FormatWhole,
        validate: ValidateDebugPort,
        allowsNull: false,
        storage: SettingStorage.Local,
        allowCLI: true,
        timing: SettingTiming.AtStartup);

    /// <summary>
    /// Gets the browser cache folder: the user data folder's <c>Browser</c> folder, then the fixed <c>default</c> profile.
    /// </summary>
    /// <returns>The browser cache folder's absolute path.</returns>
    internal static string CachePath() =>
        Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", ProfileName);

    // The port's integer syntax: plain decimal digits with no sign and no leading zero.
    private static Result<int> ParseDebugPortInteger(string text) =>
        Setting.TryParseWhole(text, out int port) ? new Ok<int>(port) : Setting.Refuse<int>(DebugPortName, text, DebugPortAllowed);

    // 0, or a port from 1024 to 65535.
    private static string? ValidateDebugPort(int port) =>
        port == 0 || port is >= 1024 and <= 65535 ? null : Setting.Refusal(DebugPortName, Setting.FormatWhole(port), DebugPortAllowed);
}
