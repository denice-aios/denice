// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// The settings a test layer declares, in the order given, added with <c>Add&lt;ISettingDeclarations&gt;(...)</c> as a
/// library registers its own.
/// </summary>
/// <param name="settings">The settings, in order.</param>
public sealed class TestSettingDeclarations(params Setting[] settings) : ISettingDeclarations
{
    /// <inheritdoc />
    public IReadOnlyList<Setting> Settings { get; } = settings;
}
