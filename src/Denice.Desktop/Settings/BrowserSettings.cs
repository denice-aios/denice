// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Settings;

/// <summary>
/// The embedded browser's settings: its local cache profile, its optional localhost debugging port, and how long a
/// borrowed browser GPU frame copy may stay pending. Registered in the desktop's Registration.Register and read through
/// <see cref="ISettings"/> at use.
/// </summary>
internal static class BrowserSettings
{
    private const string ProfileName = "browser.profile";
    private const string ProfileAllowed = "1 to 64 letters, digits, underscores, or hyphens";
    private const string DebugPortName = "browser.debugPort";
    private const string DebugPortAllowed = "0 to disable, or a port from 1024 to 65535";
    private const string GpuCopyTimeoutName = "browser.gpuCopyTimeoutSeconds";

    // The largest browser GPU copy deadline, in seconds.
    private const int MaxGpuCopyTimeoutSeconds = 300;

    private static readonly string GpuCopyTimeoutAllowed =
        $"a whole number of seconds from 1 to {MaxGpuCopyTimeoutSeconds.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Gets the local browser cache profile: its folder under the user data folder's <c>Browser</c> folder.</summary>
    internal static Setting<string> Profile { get; } = new(
        ProfileName,
        "The local browser cache profile setting.",
        "default",
        text => text.Length is > 0 and <= 64 && text.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-')
            ? new Ok<string>(text)
            : SettingText.Refuse<string>(ProfileName, text, ProfileAllowed),
        value => value,
        SettingTakesEffect.NextStart,
        saved: true,
        commandLine: false);

    /// <summary>Gets the optional localhost browser debugging port; zero turns debugging off.</summary>
    internal static Setting<int> DebugPort { get; } = new(
        DebugPortName,
        "The optional localhost browser debugging port.",
        0,
        text => SettingText.TryWhole(text, out int port) && (port == 0 || port is >= 1024 and <= 65535)
            ? new Ok<int>(port)
            : SettingText.Refuse<int>(DebugPortName, text, DebugPortAllowed),
        SettingText.Whole,
        SettingTakesEffect.NextStart,
        saved: true,
        commandLine: false);

    /// <summary>
    /// Gets how long a borrowed browser GPU frame copy may stay pending before the browser compositor ends the process: read
    /// at each copy.
    /// </summary>
    internal static Setting<TimeSpan> GpuCopyTimeout { get; } = new(
        GpuCopyTimeoutName,
        "How long the Windows browser compositor waits for one GPU frame copy before ending the process.",
        TimeSpan.FromSeconds(10),
        text => SettingText.TryWhole(text, out int seconds) && seconds is >= 1 and <= MaxGpuCopyTimeoutSeconds
            ? new Ok<TimeSpan>(TimeSpan.FromSeconds(seconds))
            : SettingText.Refuse<TimeSpan>(GpuCopyTimeoutName, text, GpuCopyTimeoutAllowed),
        value => SettingText.Whole((int)value.TotalSeconds),
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>
    /// Gets the selected browser profile's folder: the user data folder's <c>Browser</c> folder, then the profile
    /// (<see cref="Profile"/>). Read at each use.
    /// </summary>
    /// <returns>The browser cache folder's absolute path.</returns>
    internal static string CachePath() =>
        Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", ServiceLookup.Get<ISettings>().Read(Profile));
}
