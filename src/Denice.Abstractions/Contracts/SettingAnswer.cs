// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// What a provider answers for a setting it holds: a value, pass through (a lower provider decides), or halt (any read of
/// the setting fails, naming it and the provider).
/// </summary>
public readonly record struct SettingAnswer
{
    private SettingAnswer(string? text, bool halts)
    {
        Text = text;
        Halts = halts;
    }

    /// <summary>Gets the answer that leaves the setting to the providers below.</summary>
    public static SettingAnswer PassThrough { get; }

    /// <summary>Gets the answer that makes every read of the setting fail.</summary>
    public static SettingAnswer Halt { get; } = new(null, halts: true);

    /// <summary>Gets the value as text, or <see langword="null"/> when the answer is pass through or halt.</summary>
    public string? Text { get; }

    /// <summary>Gets a value indicating whether the answer halts the setting.</summary>
    public bool Halts { get; }

    /// <summary>Gets a value indicating whether the answer leaves the setting to the providers below.</summary>
    public bool PassesThrough => Text is null && !Halts;

    /// <summary>The provider sets the setting to a value.</summary>
    /// <param name="text">The value as text.</param>
    /// <returns>The answer.</returns>
    public static SettingAnswer Value(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new(text, halts: false);
    }
}
