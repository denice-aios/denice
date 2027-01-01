// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Tests.Settings;

/// <summary>
/// A read-only provider a resolution test places in a standalone manager's list: it answers from a table of assignments the
/// test owns and changes, accepts the settings the test says, and counts its reads, so a test sees which providers a read
/// reached; or it throws when read, the witness that a read stopped above it. Its id is any the test gives, a source's own id included. Not a mock of the resolver: the manager under test is
/// the real one.
/// </summary>
internal sealed class ProviderStub : ISettingsProvider
{
    private readonly IReadOnlyDictionary<string, SettingAssignment> values;
    private readonly Func<Setting, bool> accepts;
    private readonly Dictionary<string, int>? reads;

    private ProviderStub(string id, IReadOnlyDictionary<string, SettingAssignment> values, Func<Setting, bool> accepts, Dictionary<string, int>? reads)
    {
        Id = new SettingsProviderId(id);
        this.values = values;
        this.accepts = accepts;
        this.reads = reads;
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; }

    /// <inheritdoc />
    public bool Accepts(Setting setting) => accepts(setting);

    /// <inheritdoc />
    public SettingAssignment Read(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (reads is null)
        {
            throw new InvalidOperationException($"{Id} was read for {setting.Name}, below a provider that had already answered.");
        }

        reads[setting.Name] = reads.GetValueOrDefault(setting.Name) + 1;
        return values.GetValueOrDefault(setting.Name);
    }

    /// <inheritdoc />
    public bool IsDirty(Setting setting) => false;

    /// <summary>Makes a stub that accepts every setting.</summary>
    /// <param name="id">The provider's id.</param>
    /// <param name="values">The assignments it answers with, by setting name; a missing name is unassigned.</param>
    /// <param name="reads">Counts each read, by setting name.</param>
    /// <returns>The stub.</returns>
    internal static ISettingsProvider Create(string id, IReadOnlyDictionary<string, SettingAssignment> values, Dictionary<string, int> reads) =>
        new ProviderStub(id, values, _ => true, reads);

    /// <summary>Makes a stub that accepts only the settings <paramref name="accepts"/> chooses.</summary>
    /// <param name="id">The provider's id.</param>
    /// <param name="values">The assignments it answers with, by setting name; a missing name is unassigned.</param>
    /// <param name="accepts">Which settings it accepts.</param>
    /// <returns>The stub.</returns>
    internal static ISettingsProvider Create(string id, IReadOnlyDictionary<string, SettingAssignment> values, Func<Setting, bool> accepts) =>
        new ProviderStub(id, values, accepts, new Dictionary<string, int>(StringComparer.Ordinal));

    /// <summary>
    /// Makes a stub that accepts every setting and throws when it is read: the witness that a read stopped above it.
    /// </summary>
    /// <param name="id">The provider's id.</param>
    /// <returns>The stub.</returns>
    internal static ISettingsProvider Throwing(string id) =>
        new ProviderStub(id, new Dictionary<string, SettingAssignment>(StringComparer.Ordinal), _ => true, reads: null);
}
