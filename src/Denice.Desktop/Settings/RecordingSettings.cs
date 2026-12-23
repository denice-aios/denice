// Copyright (c) Denice.ai. All rights reserved.

using System.Drawing;
using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The recording's settings, listed in <see cref="DesktopSettings.Declarations"/> and read through <see cref="ISettings"/>
/// at use.
/// </summary>
internal static class RecordingSettings
{
    /// <summary>The smallest fixed recording width.</summary>
    private const int MinWidth = 320;

    /// <summary>The smallest fixed recording height.</summary>
    private const int MinHeight = 240;

    /// <summary>The largest fixed recording width, inside the NVENC, Media Foundation and AVFoundation limits.</summary>
    private const int MaxWidth = 3840;

    /// <summary>The largest fixed recording height, inside the NVENC, Media Foundation and AVFoundation limits.</summary>
    private const int MaxHeight = 2160;

    private const string SizeName = "recording.size";
    private const string WindowText = "window";

    private static readonly string SizeAllowed = string.Create(
        CultureInfo.InvariantCulture,
        $"{WindowText}, or <width>x<height> in even pixels from {MinWidth}x{MinHeight} to {MaxWidth}x{MaxHeight}");

    /// <summary>
    /// Gets the size a recorded run draws and records at off-screen, the window showing it fitted, or
    /// <see langword="null"/> (the default; the text <c>window</c> is also accepted) to follow the window; a run that is not
    /// recorded always follows the window. Not saved; given on the command line as <c>--recording.size</c>, by a diagnostics
    /// script or by a test.
    /// </summary>
    internal static Setting<Size?> Size { get; } = new(
        name: SizeName,
        description: "The size a recorded run draws and records at, whatever the window's size.",
        defaultValue: null,
        parseNonNull: Parse,
        formatNonNull: value => value is { } size ? string.Create(CultureInfo.InvariantCulture, $"{size.Width}x{size.Height}") : WindowText,
        validate: _ => null,
        allowsNull: true,
        storage: SettingStorage.None,
        allowCLI: true,
        timing: SettingTiming.AtStartup);

    /// <summary>
    /// Reads a <c>recording.size</c> value: <c>window</c>, or <c>&lt;width&gt;x&lt;height&gt;</c> with both plain whole
    /// numbers with no leading zero, even (H.264 needs even sizes), and inside the bounds.
    /// </summary>
    private static Result<Size?> Parse(string text)
    {
        if (text is WindowText)
        {
            return new Ok<Size?>(null);
        }

        int separator = text.IndexOf('x', StringComparison.Ordinal);
        return separator >= 0
            && TryParseEven(text[..separator], MinWidth, MaxWidth, out int width)
            && TryParseEven(text[(separator + 1)..], MinHeight, MaxHeight, out int height)
                ? new Ok<Size?>(new Size(width, height))
                : Setting.Refuse<Size?>(SizeName, text, SizeAllowed);
    }

    // An even whole number in plain decimal digits with no sign and no leading zero, inside the bounds.
    private static bool TryParseEven(string text, int min, int max, out int number) =>
        Setting.TryParseWhole(text, out number) && number >= min && number <= max && number % 2 == 0;
}
