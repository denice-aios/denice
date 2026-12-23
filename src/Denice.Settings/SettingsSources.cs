// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// The ids of the specified settings sources and their precedence, highest first: Test; CLI; Diagnostics; the designated
/// storage (Local or Server), or in a test manager the read-through bridge to its existing manager; then Default. A manager refuses a provider list that puts a source above one with higher precedence; a provider whose id is
/// not one of these is not placed by this order.
/// </summary>
internal static class SettingsSources
{
    /// <summary>The Test provider's id.</summary>
    internal static readonly SettingsProviderId Test = new("test");

    /// <summary>The id of the provider a test manager reads its existing manager through.</summary>
    internal static readonly SettingsProviderId ReadThrough = new("read-through");

    /// <summary>The command-line provider's id.</summary>
    internal static readonly SettingsProviderId CommandLine = new("command-line");

    /// <summary>The Diagnostics provider's id.</summary>
    internal static readonly SettingsProviderId Diagnostics = new("diagnostics");

    /// <summary>The Local provider's id: its file's name.</summary>
    internal static readonly SettingsProviderId Local = new(SettingsFileProvider.FileName);

    /// <summary>The id reserved for the future Server provider.</summary>
    internal static readonly SettingsProviderId Server = new("server");

    /// <summary>The Default provider's id.</summary>
    internal static readonly SettingsProviderId Default = new("shipped");

    /// <summary>Gets a source's place in the precedence, lower first.</summary>
    /// <param name="id">The provider's id.</param>
    /// <returns>Its place, or <see langword="null"/> when the id is not a specified source.</returns>
    internal static int? Rank(SettingsProviderId id)
    {
        if (id == Test)
        {
            return 0;
        }

        if (id == CommandLine)
        {
            return 1;
        }

        if (id == Diagnostics)
        {
            return 2;
        }

        if (id == Local || id == Server || id == ReadThrough)
        {
            return 3;
        }

        return id == Default ? 4 : null;
    }
}
