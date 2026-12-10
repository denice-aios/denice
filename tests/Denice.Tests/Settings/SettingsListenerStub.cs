// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Tests.Settings;

/// <summary>A listener a test adds to its layer: it notes the name of each setting it is told changed.</summary>
internal sealed class SettingsListenerStub : ISettingsListener
{
    private readonly List<string> heard;

    private SettingsListenerStub(List<string> heard) => this.heard = heard;

    /// <inheritdoc />
    public void Changed(Setting setting) => heard.Add(setting.Name);

    /// <summary>Makes a listener that notes into <paramref name="heard"/>.</summary>
    /// <param name="heard">Where the names go, in the order heard.</param>
    /// <returns>The listener.</returns>
    internal static ISettingsListener Create(List<string> heard) => new SettingsListenerStub(heard);
}
