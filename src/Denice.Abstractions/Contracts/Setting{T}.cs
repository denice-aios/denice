// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One typed setting, declared by the feature that owns it. Parsing lives in one method: the default text, the check and
/// the typed read all come from <see cref="Parse"/> and <see cref="Format"/>.
/// </summary>
/// <typeparam name="T">The setting's value type.</typeparam>
public sealed record Setting<T> : Setting
{
    private readonly Func<string, Result<T>> parse;
    private readonly Func<T, string> format;

    /// <summary>Initializes a new instance of the <see cref="Setting{T}"/> class.</summary>
    /// <param name="name">The setting's name, such as <c>webengine.gpuProcess</c>.</param>
    /// <param name="description">Display text for command-line help and the settings UI.</param>
    /// <param name="default">The value when no provider sets it.</param>
    /// <param name="parse">Reads a text as a value, or says why the text is refused.</param>
    /// <param name="format">Writes a value as the text <paramref name="parse"/> reads back.</param>
    /// <param name="takesEffect">When a change takes effect.</param>
    /// <param name="saved">Whether the setting may be saved (in <c>settings.yaml</c>).</param>
    /// <param name="commandLine">Whether the setting is accepted on the command line as <c>--&lt;name&gt;</c>.</param>
    public Setting(
        string name,
        string description,
        T @default,
        Func<string, Result<T>> parse,
        Func<T, string> format,
        SettingTakesEffect takesEffect,
        bool saved,
        bool commandLine)
        : base(name, description, takesEffect, saved, commandLine)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(format);
        Default = @default;
        this.parse = parse;
        this.format = format;
    }

    /// <summary>Gets the value when no provider sets it.</summary>
    public T Default { get; }

    /// <inheritdoc />
    public override string DefaultText => Format(Default);

    /// <summary>Reads a text as this setting's value.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The value, or why the text is refused.</returns>
    public Result<T> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return parse(text);
    }

    /// <summary>Writes a value as the text <see cref="Parse"/> reads back.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    public string Format(T value) => format(value);

    /// <inheritdoc />
    public override string? Problem(string text) => Parse(text).Match<string?>(_ => null, problem => problem);
}
