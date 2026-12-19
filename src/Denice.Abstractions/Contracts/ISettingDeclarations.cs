// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The settings one library declares, in the order the catalog lists them. Each library that declares settings registers
/// one with <c>r.Add&lt;ISettingDeclarations&gt;(...)</c>; the catalog collects every library's, production's first, then
/// each test layer's. The settings themselves are data and are never registered in the lookup.
/// </summary>
public interface ISettingDeclarations
{
    /// <summary>Gets the library's settings, in order.</summary>
    IReadOnlyList<Setting> Settings { get; }
}
