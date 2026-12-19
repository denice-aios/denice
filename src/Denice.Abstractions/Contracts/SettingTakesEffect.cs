// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// When a change to a setting takes effect: at once, or when Denice next starts. A <see cref="NextStart"/> setting is read
/// once per run; a change saved while Denice runs shows as pending until the restart.
/// </summary>
public enum SettingTakesEffect
{
    /// <summary>The next read sees the change.</summary>
    Immediately,

    /// <summary>The change waits for the next start; until then it shows as pending.</summary>
    NextStart,
}
