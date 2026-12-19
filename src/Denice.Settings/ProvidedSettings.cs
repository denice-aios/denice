// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// The one door for reading and writing settings (<see cref="ISettings"/>). It keeps nothing: at each read it fetches the
/// registered providers (<c>ServiceLookup.All&lt;ISettingsProvider&gt;()</c>, production's first, then each test layer's on
/// top) and asks the ones that hold the setting from the top down; the first answer that is not pass through decides. A
/// read is first told to every provider that notices reads (<see cref="INoticingSettingsProvider"/>), whichever answers.
/// <see cref="Read{T}"/> and <see cref="Describe(Setting)"/> use that one resolution, so they cannot disagree. A refused
/// change, reset or restore is returned, never thrown.
/// </summary>
internal sealed class ProvidedSettings : ISettings
{
    /// <summary>Initializes a new instance of the <see cref="ProvidedSettings"/> class.</summary>
    /// <param name="providers">The registered providers, lowest first; only checked, not kept.</param>
    /// <exception cref="InvalidOperationException">Two providers have the same id; the start stops, naming both.</exception>
    internal ProvidedSettings(IReadOnlyList<ISettingsProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (providers.GroupBy(provider => provider.Id).FirstOrDefault(same => same.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException(
                $"Two settings providers have the id {twice.Key}: {twice.First().GetType().Name} and {twice.ElementAt(1).GetType().Name}.");
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SettingsProviderId> Versioned =>
        [.. ServiceLookup.All<ISettingsProvider>().OfType<IVersionedSettingsProvider>().Select(provider => provider.Id)];

    /// <inheritdoc />
    public T Read<T>(Setting<T> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        IReadOnlyList<ISettingsProvider> providers = ProvidersFor(setting);
        foreach (INoticingSettingsProvider noticing in providers.OfType<INoticingSettingsProvider>())
        {
            noticing.Noticed(setting);
        }

        Answered answered = Resolve(setting, providers, providers.Count);
        return setting.Parse(answered.Text).Match(
            value => value,
            problem => throw new InvalidOperationException(
                $"{providers[answered.Index].Id} gave {setting.Name} the value '{answered.Text}', which it refuses: {problem}"));
    }

    /// <inheritdoc />
    public SettingValue Describe(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Describe(setting, ProvidersFor(setting));
    }

    /// <inheritdoc />
    public Result<SettingValue> Change(Setting setting, string text)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<ISettingsProvider> providers = ProvidersFor(setting);
        if (setting.Problem(text) is { } problem)
        {
            return new Refused<SettingValue>(problem);
        }

        return Write(setting, providers, writer => writer.Change(setting, text));
    }

    /// <inheritdoc />
    public Result<SettingValue> Reset(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Write(setting, ProvidersFor(setting), writer => writer.Reset(setting));
    }

    /// <inheritdoc />
    public IReadOnlyList<SettingsVersion> Versions(SettingsProviderId provider) => VersionedProvider(provider).Versions();

    /// <inheritdoc />
    public Result<SettingsVersion> Restore(SettingsProviderId provider, int number) => VersionedProvider(provider).Restore(number);

    /// <inheritdoc />
    public SettingsProviderInfo Provider(SettingsProviderId id)
    {
        ISettingsProvider provider = ServiceLookup.All<ISettingsProvider>().FirstOrDefault(each => each.Id == id)
            ?? throw new InvalidOperationException($"No settings provider has the id {id}.");
        return new SettingsProviderInfo(provider.Id.Value, provider is IWritableSettingsProvider);
    }

    /// <summary>
    /// Whether the value code reads for a setting changed when one provider's answer for it changed: the answer that
    /// decides it now against the one that decided it while that provider still gave its answer from before. A change a
    /// higher provider overrides, or one that leaves the read value as it was (a reset of a value equal to the one below),
    /// is not one. The providers below are asked only when the changed provider passes through before or after.
    /// </summary>
    /// <param name="setting">The setting.</param>
    /// <param name="providers">The registered providers, lowest first.</param>
    /// <param name="changed">The provider whose answer changed.</param>
    /// <param name="before">That provider's answer before the change.</param>
    /// <returns><see langword="true"/> when the read value changed.</returns>
    internal static bool ReadValueChanged(
        Setting setting, IReadOnlyList<ISettingsProvider> providers, SettingsProviderId changed, SettingAnswer before)
    {
        int index = providers.ToList().FindIndex(provider => provider.Id == changed);
        if (index < 0 || !providers[index].Holds(setting))
        {
            return false;
        }

        SettingAnswer now = providers[index].Answer(setting);
        if (now == before || !Decide(setting, providers, providers.Count, index + 1).Answer.PassesThrough)
        {
            return false;
        }

        if (!now.PassesThrough && !before.PassesThrough)
        {
            return true;
        }

        SettingAnswer below = Decide(setting, providers, index, lowest: 0).Answer;
        return (now.PassesThrough ? below : now) != (before.PassesThrough ? below : before);
    }

    // The providers, after checking the setting is the registered one of its name: an unregistered setting fails when used.
    private static IReadOnlyList<ISettingsProvider> ProvidersFor(Setting setting)
    {
        if (SettingsCatalog.UnregisteredProblem(setting) is { } problem)
        {
            throw new InvalidOperationException(problem + ".");
        }

        return ServiceLookup.All<ISettingsProvider>();
    }

    // Asks the providers below index `below` that hold the setting, from the top down; the first answer that is not pass
    // through decides. A halt fails the read, naming the setting and the provider.
    private static Answered Resolve(Setting setting, IReadOnlyList<ISettingsProvider> providers, int below)
    {
        Decided decided = Decide(setting, providers, below, lowest: 0);
        if (decided.Answer.Halts)
        {
            throw new InvalidOperationException($"{setting.Name} is halted by the {providers[decided.Index].Id} settings provider.");
        }

        return decided.Answer.Text is { } text
            ? new Answered(text, decided.Index)
            : throw new InvalidOperationException($"No settings provider answers {setting.Name}.");
    }

    // Asks the providers from just below index `below` down to index `lowest` that hold the setting, from the top down, for
    // the first answer that is not pass through, with the index of the provider that gave it; pass through at -1 when none
    // does.
    private static Decided Decide(Setting setting, IReadOnlyList<ISettingsProvider> providers, int below, int lowest)
    {
        for (int index = below - 1; index >= lowest; index--)
        {
            ISettingsProvider provider = providers[index];
            if (!provider.Holds(setting))
            {
                continue;
            }

            SettingAnswer answer = provider.Answer(setting);
            if (!answer.PassesThrough)
            {
                return new Decided(answer, index);
            }
        }

        return new Decided(SettingAnswer.PassThrough, -1);
    }

    // The index of the highest writable provider that holds the setting, or -1 when none does.
    private static int WriterIndex(Setting setting, IReadOnlyList<ISettingsProvider> providers)
    {
        for (int index = providers.Count - 1; index >= 0; index--)
        {
            if (providers[index] is IWritableSettingsProvider && providers[index].Holds(setting))
            {
                return index;
            }
        }

        return -1;
    }

    // Saves through the highest writable provider that holds the setting; the provider's refusal, or none holding it, is
    // returned as the problem.
    private static Result<SettingValue> Write(
        Setting setting, IReadOnlyList<ISettingsProvider> providers, Func<IWritableSettingsProvider, string?> write)
    {
        int index = WriterIndex(setting, providers);
        if (index < 0)
        {
            return new Refused<SettingValue>($"{setting.Name} cannot be saved: no writable settings provider holds it.");
        }

        return write((IWritableSettingsProvider)providers[index]) is { } problem
            ? new Refused<SettingValue>(problem)
            : new Ok<SettingValue>(Describe(setting, providers));
    }

    private static SettingValue Describe(Setting setting, IReadOnlyList<ISettingsProvider> providers)
    {
        Answered answered = Resolve(setting, providers, providers.Count);
        int writer = WriterIndex(setting, providers);
        SettingsProviderId? writesTo = writer < 0 ? null : providers[writer].Id;
        SettingsProviderId? overriddenBy = writer >= 0 && answered.Index > writer ? providers[answered.Index].Id : null;
        string? pending = null;
        if (writer >= 0 && setting.TakesEffect == SettingTakesEffect.NextStart
            && ((IWritableSettingsProvider)providers[writer]).Pending(setting) is { } waiting)
        {
            pending = waiting.Text ?? Resolve(setting, providers, writer).Text;
        }

        return new SettingValue(setting, answered.Text, providers[answered.Index].Id, writesTo, overriddenBy, pending);
    }

    private static IVersionedSettingsProvider VersionedProvider(SettingsProviderId id) =>
        ServiceLookup.All<ISettingsProvider>().OfType<IVersionedSettingsProvider>().FirstOrDefault(provider => provider.Id == id)
            ?? throw new InvalidOperationException($"No settings provider with the id {id} keeps a history of settings.");

    // The text that decided a read and the index of the provider that gave it.
    private readonly record struct Answered(string Text, int Index);

    // The answer that decided a setting (a value, a halt, or pass through when none did) and the index of the provider that
    // gave it.
    private readonly record struct Decided(SettingAnswer Answer, int Index);
}
