// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;

namespace Denice.Updates;

/// <summary>
/// The update settings, declared by Updates and registered in its <see cref="Registration"/>. Each takes effect at once,
/// may be saved in <c>settings.yaml</c>, and is not accepted on the command line. Code reads them through
/// <see cref="ISettings"/> at the moment it needs the value.
/// </summary>
public static class UpdateSettings
{
    /// <summary>The <c>updates.channel</c> value for stable releases only, the default.</summary>
    internal const string StableChannel = "stable";

    /// <summary>The <c>updates.channel</c> value that adds the pre-release builds.</summary>
    internal const string PreReleaseChannel = "pre-release";

    /// <summary>The <c>updates.channel</c> value that adds the internal builds from the <c>fast</c> branch.</summary>
    internal const string InternalChannel = "internal";

    /// <summary>The values <c>updates.enabled</c> accepts, for messages.</summary>
    internal const string EnabledAllowed = "true or false";

    /// <summary>The values <c>updates.channel</c> accepts, for messages.</summary>
    internal const string ChannelAllowed = PreReleaseChannel + ", " + InternalChannel + " or " + StableChannel;

    /// <summary>
    /// The most hours <c>updates.checkIntervalHours</c> accepts: 720 hours is 30 days. A longer wait is in practice
    /// "never check", which <c>updates.enabled: false</c> already says plainly, and a bound keeps the value far from any
    /// overflow when it becomes a <see cref="TimeSpan"/>.
    /// </summary>
    internal const int MaxCheckIntervalHours = 720;

    private const string EnabledName = "updates.enabled";
    private const string ChannelName = "updates.channel";
    private const string CheckIntervalName = "updates.checkIntervalHours";
    private const string True = "true";
    private const string False = "false";

    /// <summary>Gets whether Denice checks for updates at all (<c>updates.enabled</c>, default <c>true</c>).</summary>
    public static Setting<bool> Enabled { get; } = new(
        EnabledName,
        "Whether Denice checks for updates.",
        true,
        text => text switch
        {
            True => new Ok<bool>(true),
            False => new Ok<bool>(false),
            _ => Refuse<bool>(EnabledName, text, EnabledAllowed),
        },
        value => value ? True : False,
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>Gets the release channel checked (<c>updates.channel</c>, default <c>stable</c>).</summary>
    public static Setting<UpdateChannel> Channel { get; } = new(
        ChannelName,
        "The release channel Denice checks for updates.",
        UpdateChannel.Stable,
        text => text switch
        {
            StableChannel => new Ok<UpdateChannel>(UpdateChannel.Stable),
            PreReleaseChannel => new Ok<UpdateChannel>(UpdateChannel.PreRelease),
            InternalChannel => new Ok<UpdateChannel>(UpdateChannel.Internal),
            _ => Refuse<UpdateChannel>(ChannelName, text, ChannelAllowed),
        },
        value => value switch
        {
            UpdateChannel.Stable => StableChannel,
            UpdateChannel.PreRelease => PreReleaseChannel,
            UpdateChannel.Internal => InternalChannel,
            _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Not an update channel."),
        },
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>
    /// Gets how long a running session waits between checks (<c>updates.checkIntervalHours</c>, default 6 hours). It is
    /// written as a whole number in plain decimal digits with no sign and no leading zero (so every YAML reader reads the
    /// same integer: YAML 1.1 reads a leading-zero number as octal), from 1 to <see cref="MaxCheckIntervalHours"/>.
    /// </summary>
    public static Setting<TimeSpan> CheckInterval { get; } = new(
        CheckIntervalName,
        "Hours a running Denice waits between update checks.",
        TimeSpan.FromHours(6),
        text => text.Length is > 0 and <= 3
            && text[0] != '0'
            && text.All(char.IsAsciiDigit)
            && int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture) is var hours and <= MaxCheckIntervalHours
                ? new Ok<TimeSpan>(TimeSpan.FromHours(hours))
                : Refuse<TimeSpan>(CheckIntervalName, text, CheckIntervalAllowed),
        value => ((int)value.TotalHours).ToString(CultureInfo.InvariantCulture),
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>Gets the values <c>updates.checkIntervalHours</c> accepts, for messages.</summary>
    internal static string CheckIntervalAllowed =>
        string.Create(CultureInfo.InvariantCulture, $"a whole number of hours from 1 to {MaxCheckIntervalHours}");

    // One wording for every refused value: the value, the setting, and what it accepts.
    private static Refused<T> Refuse<T>(string name, string text, string allowed) =>
        new($"'{text}' is not a valid value for {name}; use {allowed}");
}
