// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Actions;

/// <summary>
/// A record literal's fields, after <see cref="ArgumentLiteral.Fields"/> checked that every field it needs is given and
/// none it does not take: the reader takes each by name.
/// </summary>
internal sealed class ArgumentFields
{
    private readonly IReadOnlyDictionary<string, ArgumentLiteral> _fields;

    /// <summary>Initializes a new instance of the <see cref="ArgumentFields"/> class.</summary>
    /// <param name="fields">The checked fields by name.</param>
    internal ArgumentFields(IReadOnlyDictionary<string, ArgumentLiteral> fields) => _fields = fields;

    /// <summary>Gets a field the record needs.</summary>
    /// <param name="name">The field's name, one of the required ones.</param>
    /// <returns>The field.</returns>
    internal ArgumentLiteral Required(string name) => _fields[name];

    /// <summary>Gets a field the record may have.</summary>
    /// <param name="name">The field's name.</param>
    /// <returns>The field, or <see langword="null"/> when the record does not give it.</returns>
    internal ArgumentLiteral? Optional(string name) => _fields.GetValueOrDefault(name);
}
