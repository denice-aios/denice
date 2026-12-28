// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One typed setting, declared by the feature that owns it. It stores its typed default and its codec once: parsing
/// converts a text and then runs the same validation a typed write uses, and null is handled here, before the non-null
/// codec, so a provider never repeats parsing, validation or comparison.
/// </summary>
/// <typeparam name="T">The setting's value type.</typeparam>
public sealed record Setting<T> : Setting
{
    private readonly T defaultValue;
    private readonly Func<string, Result<T>> parseNonNull;
    private readonly Func<T, string> formatNonNull;
    private readonly Func<T, string?> validate;

    /// <summary>Initializes a new instance of the <see cref="Setting{T}"/> class.</summary>
    /// <param name="name">The setting's name, such as <c>browser.debugPort</c>.</param>
    /// <param name="description">Display text for command-line help and the settings UI.</param>
    /// <param name="defaultValue">The value the Default provider supplies.</param>
    /// <param name="parseNonNull">Reads a text that is not null as a value, or says why the text is refused.</param>
    /// <param name="formatNonNull">Writes a value that is not null as the text <paramref name="parseNonNull"/> reads back.</param>
    /// <param name="validate">Checks a value that is not null: why it is refused, or <see langword="null"/>.</param>
    /// <param name="allowsNull">Whether null is a legal value.</param>
    /// <param name="storage">Where the setting is saved persistently.</param>
    /// <param name="allowCLI">Whether the command line may supply the setting.</param>
    /// <param name="timing">When code intends to read the setting.</param>
    /// <exception cref="ArgumentException">A value type that cannot hold null is declared to allow null.</exception>
    public Setting(
        string name,
        string description,
        T defaultValue,
        Func<string, Result<T>> parseNonNull,
        Func<T, string> formatNonNull,
        Func<T, string?> validate,
        bool allowsNull,
        SettingStorage storage,
        bool allowCLI,
        SettingTiming timing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(parseNonNull);
        ArgumentNullException.ThrowIfNull(formatNonNull);
        ArgumentNullException.ThrowIfNull(validate);
        if (allowsNull && default(T) is not null)
        {
            throw new ArgumentException($"{name} cannot allow null: its value type cannot hold null.", nameof(allowsNull));
        }

        Name = name;
        Description = description;
        this.defaultValue = defaultValue;
        this.parseNonNull = parseNonNull;
        this.formatNonNull = formatNonNull;
        this.validate = validate;
        AllowsNull = allowsNull;
        Storage = storage;
        AllowCLI = allowCLI;
        Timing = timing;
    }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override string Description { get; }

    /// <inheritdoc />
    public override Type ValueType => typeof(T);

    /// <inheritdoc />
    public override object? DefaultValue => defaultValue;

    /// <inheritdoc />
    public override bool AllowsNull { get; }

    /// <inheritdoc />
    public override SettingStorage Storage { get; }

    /// <inheritdoc />
    public override bool AllowCLI { get; }

    /// <inheritdoc />
    public override SettingTiming Timing { get; }

    /// <inheritdoc />
    public override Result<object?> Parse(string? text)
    {
        if (text is null)
        {
            return Checked(null);
        }

        return parseNonNull(text).Match(value => Checked(value), problem => new Refused<object?>(problem));
    }

    /// <inheritdoc />
    public override string? Format(object? value) => value switch
    {
        null => null,
        T typed => formatNonNull(typed),
        _ => throw new ArgumentException(WrongType(value), nameof(value)),
    };

    /// <inheritdoc />
    public override string? Validate(object? value) => value switch
    {
        null => AllowsNull ? null : $"{Name} cannot be null",
        T typed => validate(typed),
        _ => WrongType(value),
    };

    /// <inheritdoc />
    public override bool ValuesEqual(object? left, object? right) => (left, right) switch
    {
        (null, null) => true,
        (T one, T other) => EqualityComparer<T>.Default.Equals(one, other),
        _ => false,
    };

    // A parsed value, validated as a typed write is.
    private Result<object?> Checked(object? value) =>
        Validate(value) is { } problem ? new Refused<object?>(problem) : new Ok<object?>(value);

    private string WrongType(object value) => $"{Name} takes a {typeof(T).Name}, not a {value.GetType().Name}";
}
