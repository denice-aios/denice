// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>Where a setting is saved persistently: exactly one of these for each setting.</summary>
public enum SettingStorage
{
    /// <summary>The local settings file, <c>settings.yaml</c>.</summary>
    Local,

    /// <summary>Server storage, reserved for a later provider; nothing saves it yet.</summary>
    Server,

    /// <summary>No persistent storage; values come only from launch inputs, tests and the default.</summary>
    None,
}
