// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Every registered setting, by name. Each assembly lists its own settings in an <see cref="ISettingDeclarations"/> it
/// registers in its own <c>Registration.Register</c> with <c>r.Add&lt;ISettingDeclarations&gt;(...)</c>; two settings with
/// the same name stop the start, naming both.
/// </summary>
public interface ISettingsCatalog
{
    /// <summary>Gets every registered setting, in the order they were registered.</summary>
    IReadOnlyList<Setting> All { get; }

    /// <summary>Finds the setting with exactly this name (names are case-sensitive).</summary>
    /// <param name="name">The name.</param>
    /// <returns>The setting, or <see langword="null"/> when no registered setting has that name.</returns>
    Setting? Find(string name);

    /// <summary>Says that a name is not a setting, listing every registered setting's name.</summary>
    /// <param name="name">The name that matched no setting.</param>
    /// <returns>The problem, without a final full stop.</returns>
    string UnknownNameProblem(string name);
}
