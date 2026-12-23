// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A mutable provider's assignments: the ones it loaded, kept privately, and the current ones its reads return. The one
/// comparison every mutable provider shares: a setting is dirty when it is <see cref="SettingTiming.AtStartup"/> and its
/// current assignment differs from the loaded one, presence first, then the declaration's typed equality. Not
/// thread-safe: its provider protects it with its own lock.
/// </summary>
internal sealed class ProviderAssignments
{
    private readonly Dictionary<string, object?> loaded;
    private Dictionary<string, object?> current;

    /// <summary>Initializes a new instance of the <see cref="ProviderAssignments"/> class.</summary>
    /// <param name="loaded">The value of each setting the provider assigned when it loaded, by name.</param>
    internal ProviderAssignments(IReadOnlyDictionary<string, object?> loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        this.loaded = new Dictionary<string, object?>(loaded, StringComparer.Ordinal);
        current = new Dictionary<string, object?>(loaded, StringComparer.Ordinal);
    }

    /// <summary>Gets the current value of each assigned setting, by name.</summary>
    internal IReadOnlyDictionary<string, object?> Current => current;

    /// <summary>Gets the current assignment of a setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The assignment.</returns>
    internal SettingAssignment Read(Setting setting) => Of(current, setting);

    /// <summary>Gets a value indicating whether an <see cref="SettingTiming.AtStartup"/> setting's current assignment
    /// differs from the loaded one; false for an <see cref="SettingTiming.Immediate"/> setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns><see langword="true"/> when it is dirty.</returns>
    internal bool IsDirty(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Timing != SettingTiming.AtStartup)
        {
            return false;
        }

        SettingAssignment was = Of(loaded, setting);
        SettingAssignment now = Of(current, setting);
        return was.IsAssigned != now.IsAssigned || (now.IsAssigned && !setting.ValuesEqual(was.Value, now.Value));
    }

    /// <summary>Makes the current assignments with one setting's assignment replaced, without publishing them.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="assignment">Its new assignment; unassigned removes it.</param>
    /// <returns>The value of each setting that would be assigned, by name.</returns>
    internal Dictionary<string, object?> With(Setting setting, SettingAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var next = new Dictionary<string, object?>(current, StringComparer.Ordinal);
        if (assignment.IsAssigned)
        {
            next[setting.Name] = assignment.Value;
        }
        else
        {
            next.Remove(setting.Name);
        }

        return next;
    }

    /// <summary>Makes assignments the current ones; the loaded ones stay as they were.</summary>
    /// <param name="next">The value of each assigned setting, by name.</param>
    internal void Publish(IReadOnlyDictionary<string, object?> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        current = new Dictionary<string, object?>(next, StringComparer.Ordinal);
    }

    private static SettingAssignment Of(Dictionary<string, object?> values, Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return values.TryGetValue(setting.Name, out object? value) ? SettingAssignment.Assigned(value) : SettingAssignment.Unassigned;
    }
}
