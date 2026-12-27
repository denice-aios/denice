// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A provider a <c>SettingsManager</c> can save into: a public extension contract so test helpers and future provider
/// assemblies can implement it. It is not a registered service; application code saves through
/// <see cref="ISettingsManager"/>, which has already validated the value.
/// </summary>
public interface IWritableSettingsProvider : ISettingsProvider
{
    /// <summary>
    /// Saves an assignment, or removes it when it is <see cref="SettingAssignment.Unassigned"/>. The provider persists and
    /// publishes the new assignment together; a refusal leaves its current assignment as it was.
    /// </summary>
    /// <param name="setting">A setting the provider accepts.</param>
    /// <param name="assignment">The new assignment, already validated.</param>
    /// <returns><see langword="null"/> when it is saved; otherwise the reason nothing was changed.</returns>
    string? Write(Setting setting, SettingAssignment assignment);
}
