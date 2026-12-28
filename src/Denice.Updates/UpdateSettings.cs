// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;

namespace Denice.Updates;

/// <summary>
/// The update settings, declared by Updates as a plain list (<see cref="Declarations"/>) that Runtime declares. Neither is
/// saved locally: <c>updates.enabled</c> has no storage and <c>updates.channel</c> is reserved for Server storage; both
/// may be given on the command line, by a diagnostics script or by a test, for this execution. Code reads them through
/// <see cref="ISettings"/> at the moment it needs the value. The interval between checks is fixed in code
/// (<see cref="UpdateLoop.CheckInterval"/>).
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

    private const string EnabledName = "updates.enabled";
    private const string ChannelName = "updates.channel";
    private const string True = "true";
    private const string False = "false";

    /// <summary>
    /// Gets whether Denice checks for updates automatically, at start and while running (<c>updates.enabled</c>, default
    /// <c>true</c>); an explicit <c>denice update</c> checks whatever it says.
    /// </summary>
    public static Setting<bool> Enabled { get; } = new(
        name: EnabledName,
        description: "Whether Denice checks for updates automatically during this execution.",
        defaultValue: true,
        parseNonNull: text => text switch
        {
            True => new Ok<bool>(true),
            False => new Ok<bool>(false),
            _ => Setting.Refuse<bool>(EnabledName, text, EnabledAllowed),
        },
        formatNonNull: value => value ? True : False,
        validate: _ => null,
        allowsNull: false,
        storage: SettingStorage.None,
        allowCLI: true,
        timing: SettingTiming.Immediate);

    /// <summary>Gets the release channel checked (<c>updates.channel</c>, default <c>stable</c>).</summary>
    public static Setting<UpdateChannel> Channel { get; } = new(
        name: ChannelName,
        description: "The release channel Denice checks for updates.",
        defaultValue: UpdateChannel.Stable,
        parseNonNull: text => text switch
        {
            StableChannel => new Ok<UpdateChannel>(UpdateChannel.Stable),
            PreReleaseChannel => new Ok<UpdateChannel>(UpdateChannel.PreRelease),
            InternalChannel => new Ok<UpdateChannel>(UpdateChannel.Internal),
            _ => Setting.Refuse<UpdateChannel>(ChannelName, text, ChannelAllowed),
        },
        formatNonNull: value => value switch
        {
            UpdateChannel.Stable => StableChannel,
            UpdateChannel.PreRelease => PreReleaseChannel,
            UpdateChannel.Internal => InternalChannel,
            _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Not an update channel."),
        },
        validate: value => Enum.IsDefined(value) ? null : $"{value} is not an update channel; use {ChannelAllowed}",
        allowsNull: false,
        storage: SettingStorage.Server,
        allowCLI: true,
        timing: SettingTiming.Immediate);

    /// <summary>Gets Updates' declarations, in order.</summary>
    public static IReadOnlyList<Setting> Declarations { get; } = [Enabled, Channel];
}
