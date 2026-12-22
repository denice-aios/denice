// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// What a provider holds for a setting: no assignment (the next provider is asked), or an assigned value, which ends the
/// read even when the value is null.
/// </summary>
public readonly record struct SettingAssignment
{
    private SettingAssignment(bool isAssigned, object? value)
    {
        IsAssigned = isAssigned;
        Value = value;
    }

    /// <summary>Gets the assignment that leaves the setting to the next provider.</summary>
    public static SettingAssignment Unassigned => default;

    /// <summary>Gets a value indicating whether the provider assigns the setting.</summary>
    public bool IsAssigned { get; }

    /// <summary>Gets the assigned value; null is a legal assigned value when the setting allows it.</summary>
    public object? Value { get; }

    /// <summary>The provider supplies this value, null included, and the read stops here.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The assignment.</returns>
    public static SettingAssignment Assigned(object? value) => new(true, value);
}
