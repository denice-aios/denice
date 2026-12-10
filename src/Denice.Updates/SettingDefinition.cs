// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;

namespace Denice.Updates;

/// <summary>
/// One setting Denice knows: its name, its default, and which values it accepts. Settings are deliberately few and
/// temporary (they move to the database later), and every value is a single plain word.
/// </summary>
internal sealed class SettingDefinition
{
    /// <summary>The local browser cache profile setting.</summary>
    internal const string BrowserProfileName = "browser.profile";

    /// <summary>The optional localhost browser debugging port.</summary>
    internal const string BrowserDebugPortName = "browser.debugPort";

    /// <summary>How long the Windows browser compositor waits for one GPU frame copy before ending the process.</summary>
    internal const string BrowserGpuCopyTimeoutSecondsName = "browser.gpuCopyTimeoutSeconds";

    /// <summary>The largest browser GPU copy deadline, in seconds.</summary>
    internal const int MaxBrowserGpuCopyTimeoutSeconds = 300;

    /// <summary>
    /// Where the web engine's graphics (GPU) process runs: inside Denice's own process (the default; Tim, 2026-12-05: "Okay
    /// then I approve the minimal switch."), or as its own process, as the forced graphics crash test runs it (decided
    /// 2026-12-06: that test runs with the graphics out).
    /// </summary>
    internal const string WebEngineGpuProcessName = "webengine.gpuProcess";

    /// <summary>The <c>webengine.gpuProcess</c> value that runs the web engine's graphics inside Denice's own process.</summary>
    internal const string GpuInProcess = "in-process";

    /// <summary>The <c>webengine.gpuProcess</c> value that runs the web engine's graphics as their own process.</summary>
    internal const string GpuOwnProcess = "own-process";

    /// <summary>The default local browser profile.</summary>
    internal const string BrowserProfileDefault = "default";

    /// <summary>The size a recorded run draws and records at, whatever the window's size.</summary>
    internal const string RecordingSizeName = "recording.size";

    /// <summary>The <c>recording.size</c> value that records at the window's own size.</summary>
    internal const string RecordingSizeWindow = "window";

    /// <summary>The smallest fixed recording width.</summary>
    internal const int MinRecordingWidth = 320;

    /// <summary>The smallest fixed recording height.</summary>
    internal const int MinRecordingHeight = 240;

    /// <summary>The largest fixed recording width, inside the NVENC, Media Foundation and AVFoundation limits.</summary>
    internal const int MaxRecordingWidth = 3840;

    /// <summary>The largest fixed recording height, inside the NVENC, Media Foundation and AVFoundation limits.</summary>
    internal const int MaxRecordingHeight = 2160;

    private readonly Func<string, bool> _accepts;

    private SettingDefinition(string name, string defaultValue, string allowed, Func<string, bool> accepts)
    {
        Name = name;
        DefaultValue = defaultValue;
        Allowed = allowed;
        _accepts = accepts;
    }

    /// <summary>Gets every setting, in the order they are listed and written.</summary>
    internal static IReadOnlyList<SettingDefinition> All { get; } =
    [
        new(BrowserDebugPortName, "0", "0 to disable, or a port from 1024 to 65535", value => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && (port == 0 || port is >= 1024 and <= 65535)),
        new(
            BrowserGpuCopyTimeoutSecondsName,
            "10",
            $"a whole number of seconds from 1 to {MaxBrowserGpuCopyTimeoutSeconds.ToString(CultureInfo.InvariantCulture)}",
            value => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds is >= 1 and <= MaxBrowserGpuCopyTimeoutSeconds),
        new(WebEngineGpuProcessName, GpuOwnProcess, $"{GpuInProcess} or {GpuOwnProcess}", value => value is GpuInProcess or GpuOwnProcess),
        new(BrowserProfileName, BrowserProfileDefault, "1 to 64 letters, digits, underscores, or hyphens", value => value.Length is > 0 and <= 64 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-')),
        new(
            RecordingSizeName,
            RecordingSizeWindow,
            string.Create(CultureInfo.InvariantCulture, $"{RecordingSizeWindow}, or <width>x<height> in even pixels from {MinRecordingWidth}x{MinRecordingHeight} to {MaxRecordingWidth}x{MaxRecordingHeight}"),
            value => value is RecordingSizeWindow || TryParseRecordingSize(value, out _, out _)),
        Declared(UpdateSettings.Enabled, UpdateSettings.EnabledAllowed),
        Declared(UpdateSettings.Channel, UpdateSettings.ChannelAllowed),
        Declared(UpdateSettings.CheckInterval, UpdateSettings.CheckIntervalAllowed),
    ];

    /// <summary>Gets the setting's name, as written in <c>settings.yaml</c> and on the command line.</summary>
    internal string Name { get; }

    /// <summary>Gets the value the setting has when nothing sets it.</summary>
    internal string DefaultValue { get; }

    /// <summary>Gets a description of the values the setting accepts, for messages.</summary>
    internal string Allowed { get; }

    /// <summary>Finds the setting with exactly this name (names are case-sensitive).</summary>
    /// <param name="name">The name to look up.</param>
    /// <returns>The setting, or <see langword="null"/> when no setting has that name.</returns>
    internal static SettingDefinition? Find(string name) =>
        All.FirstOrDefault(setting => string.Equals(setting.Name, name, StringComparison.Ordinal));

    /// <summary>Describes a name that is not a setting, listing the names that are.</summary>
    /// <param name="name">The unknown name.</param>
    /// <returns>The problem, for a message.</returns>
    internal static string UnknownNameProblem(string name) =>
        $"'{name}' is not a setting; the settings are {string.Join(", ", All.Select(setting => setting.Name))}";

    /// <summary>
    /// Reads a fixed <c>recording.size</c> value, <c>&lt;width&gt;x&lt;height&gt;</c>: both plain whole numbers with no
    /// leading zero, even (H.264 needs even sizes), and inside the bounds.
    /// </summary>
    /// <param name="value">The value as written.</param>
    /// <param name="width">The width in pixels, or zero when the value is not a fixed size.</param>
    /// <param name="height">The height in pixels, or zero when the value is not a fixed size.</param>
    /// <returns><see langword="true"/> when the value is a valid fixed size.</returns>
    internal static bool TryParseRecordingSize(string value, out int width, out int height)
    {
        width = 0;
        height = 0;
        int separator = value.IndexOf('x', StringComparison.Ordinal);
        if (separator < 0
            || !TryParseEven(value[..separator], MinRecordingWidth, MaxRecordingWidth, out int parsedWidth)
            || !TryParseEven(value[(separator + 1)..], MinRecordingHeight, MaxRecordingHeight, out int parsedHeight))
        {
            return false;
        }

        width = parsedWidth;
        height = parsedHeight;
        return true;
    }

    /// <summary>Gets a value indicating whether the setting accepts <paramref name="value"/> exactly as written.</summary>
    /// <param name="value">The value to check.</param>
    /// <returns><see langword="true"/> when the value is valid for this setting.</returns>
    internal bool Accepts(string value) => _accepts(value);

    /// <summary>Describes a value this setting does not accept, naming what it does accept.</summary>
    /// <param name="value">The refused value.</param>
    /// <returns>The problem, for a message.</returns>
    internal string InvalidValueProblem(string value) => $"'{value}' is not a valid value for {Name}; use {Allowed}";

    // A setting a feature now declares as a Setting<T>: its name, default and check come from that one declaration.
    private static SettingDefinition Declared(Setting setting, string allowed) =>
        new(setting.Name, setting.DefaultText, allowed, value => setting.Problem(value) is null);

    // An even whole number in plain decimal digits with no sign and no leading zero, inside the bounds.
    private static bool TryParseEven(string value, int min, int max, out int number)
    {
        number = 0;
        if (value.Length is 0 or > 4 || value[0] == '0' || !value.All(char.IsAsciiDigit))
        {
            return false;
        }

        number = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return number >= min && number <= max && number % 2 == 0;
    }
}
