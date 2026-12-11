// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// The settings file Denice owns and changes through Denice: <c>settings.yaml</c> in the per-user Denice data folder
/// (<see cref="IUserDataFolder"/>), outside the install folder so updates never touch it. It holds a setting whose
/// <see cref="Setting.Saved"/> is true. A missing file means every setting passes through to the providers below. The file
/// holds only the settings that were set and not reset; <see cref="Change"/> and <see cref="Reset"/> rewrite it whole in one
/// step, so a crash never leaves half a file.
/// <para>
/// It loads the file once, on first read, and again only when the file's path changes (as it does between tests with
/// different homes); hand edits are not watched and take effect at the next start. It holds the restart values: a
/// <see cref="SettingTakesEffect.NextStart"/> setting is answered from the file as it loaded, and a change saved since
/// shows as pending (<see cref="Pending"/>). No disk is touched until the first read.
/// </para>
/// <para>
/// A broken file is fixed through Denice, never by hand (rule 7, "Nothing ships in this project unless it can be fixed in
/// Settings."). Tim, pkg-d4e90c3ce176 broken-settings: "Restore from last known good. If last known good is original
/// (reset) then that is just version 0. Upon successful loads, the file is backed up (or checked to see if already is
/// then added). A rolling list is held (say 20) and we can revert back to the last setting that worked and was still
/// close to user preferene." So every successful load adds the file's text to the <see cref="SettingsHistory"/>; a file
/// that cannot be read as valid is kept as <c>settings.yaml.broken</c> and replaced by the newest saved copy (or by
/// version 0, every default, when there is none), with one line on standard error saying so; and
/// <see cref="Versions"/> and <see cref="Restore"/> bring back any saved version by choice.
/// </para>
/// <para>
/// A file that cannot be read at all (the folder cannot be resolved, or reading fails) passes every setting through, so
/// shipped values apply, and one line on standard error says why; a <see cref="Change"/> into it is refused with the reason.
/// </para>
/// </summary>
internal sealed class SettingsFileProvider : IVersionedSettingsProvider
{
    /// <summary>The settings file's name inside the per-user Denice data folder.</summary>
    internal const string FileName = "settings.yaml";

    /// <summary>The name a broken settings file is kept under, beside it.</summary>
    internal const string BrokenFileName = FileName + ".broken";

    private const int Original = 0;

    // Loading may restore a broken file and adds to the history, so readers on different threads (the update check at
    // start, in the background, and the command in the foreground) take turns: a broken file is restored once.
    private readonly Lock gate = new();
    private readonly Dictionary<string, Loaded> loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> reported = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="SettingsFileProvider"/> class.</summary>
    internal SettingsFileProvider()
    {
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; } = new(FileName);

    /// <inheritdoc />
    public bool Holds(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return setting.Saved;
    }

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            Loaded file = File();
            if (file.Problem is not null)
            {
                return SettingAnswer.PassThrough;
            }

            IReadOnlyDictionary<string, string> values = setting.TakesEffect == SettingTakesEffect.NextStart ? file.AtStart : file.Current;
            return values.TryGetValue(setting.Name, out string? text) ? SettingAnswer.Value(text) : SettingAnswer.PassThrough;
        }
    }

    /// <inheritdoc />
    public SettingAnswer? Pending(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            Loaded file = File();
            if (file.Problem is not null)
            {
                return null;
            }

            string? atStart = file.AtStart.GetValueOrDefault(setting.Name);
            string? current = file.Current.GetValueOrDefault(setting.Name);
            if (string.Equals(atStart, current, StringComparison.Ordinal))
            {
                return null;
            }

            return current is null ? SettingAnswer.PassThrough : SettingAnswer.Value(current);
        }
    }

    /// <inheritdoc />
    public string? Change(Setting setting, string text)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(text);
        return Write(values => values[setting.Name] = text);
    }

    /// <inheritdoc />
    public string? Reset(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Write(values => values.Remove(setting.Name));
    }

    /// <inheritdoc />
    public IReadOnlyList<SettingsVersion> Versions()
    {
        lock (gate)
        {
            Loaded file = File();
            return file.Problem is { } problem
                ? throw new InvalidOperationException(CannotSave(problem))
                : [.. Candidates(file.History!).Select(candidate => candidate.Version)];
        }
    }

    /// <inheritdoc />
    public Result<SettingsVersion> Restore(int number)
    {
        SettingsVersion version;
        IReadOnlyDictionary<string, SettingAnswer> changed;
        lock (gate)
        {
            Loaded file = File();
            if (file.Problem is { } problem)
            {
                return new Refused<SettingsVersion>(CannotSave(problem));
            }

            List<SettingsCandidate> versions = Candidates(file.History!);
            if (versions.FirstOrDefault(candidate => candidate.Version.Number == number) is not { } chosen)
            {
                return new Refused<SettingsVersion>(
                    $"There is no settings version {number}; the versions are 0 to {versions.Count - 1} (see 'denice settings history').");
            }

            ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(FileName, chosen.Text);
            changed = file.Replace(chosen.Version.Values);
            version = chosen.Version;
        }

        Report(changed);
        return new Ok<SettingsVersion>(version);
    }

    /// <summary>Describes a version as one phrase: <c>version 1 (saved 2026-11-17 09:30:00 UTC; updates.channel: stable)</c>.</summary>
    /// <param name="version">The version.</param>
    /// <returns>The phrase.</returns>
    internal static string Describe(SettingsVersion version)
    {
        string saved = version.Saved is { } when
            ? "saved " + when.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "the original";
        string settings = version.Values.Count == 0
            ? "every default"
            : string.Join(", ", SavedSettings().Where(setting => version.Values.ContainsKey(setting.Name)).Select(setting => $"{setting.Name}: {version.Values[setting.Name]}"));
        return $"version {version.Number} ({saved}; {settings})";
    }

    private static string CannotSave(string problem) => $"Denice cannot save settings: {problem}";

    // The settings the file may hold, in the order they are registered.
    private static List<Setting> SavedSettings() =>
        [.. ServiceLookup.Get<ISettingsCatalog>().All.Where(setting => setting.Saved)];

    // Keeps the broken text as settings.yaml.broken (so nothing the user wrote is lost), puts the newest saved copy (or
    // version 0) in its place, and says so in one line on standard error.
    private static IReadOnlyDictionary<string, string> RestoreLastKnownGood(SettingsHistory history, string path, string brokenText, InvalidDataException broken)
    {
        SettingsCandidate lastKnownGood = Candidates(history)[0];
        IUserDataFolder folder = ServiceLookup.Get<IUserDataFolder>();
        folder.WriteTextAtomically(BrokenFileName, brokenText);
        folder.WriteTextAtomically(FileName, lastKnownGood.Text);
        ServiceLookup.Get<IConsole>().ErrorWriteLine(
            $"The settings file was broken: {broken.Message} Denice restored settings {Describe(lastKnownGood.Version)}; the broken file is kept at {path + ".broken"}.");
        return lastKnownGood.Version.Values;
    }

    // Every version that can be restored, newest first: each saved copy that still reads as valid settings (numbered from
    // 1), then version 0, every default.
    private static List<SettingsCandidate> Candidates(SettingsHistory history)
    {
        List<Setting> saved = SavedSettings();
        var versions = new List<SettingsCandidate>();
        foreach (SettingsHistoryEntry entry in history.Entries())
        {
            string text = SettingsHistory.Read(entry);
            IReadOnlyDictionary<string, string> set;
            try
            {
                set = SettingsYaml.Parse(text, entry.Path, saved);
            }
            catch (InvalidDataException)
            {
                // A copy that no longer reads as valid settings (changed by hand, or a setting that no longer exists)
                // is not offered.
                continue;
            }

            versions.Add(new SettingsCandidate(new SettingsVersion(versions.Count + 1, entry.Saved, set), text));
        }

        IReadOnlyDictionary<string, string> none = new Dictionary<string, string>(StringComparer.Ordinal);
        versions.Add(new SettingsCandidate(new SettingsVersion(Original, null, none), SettingsYaml.Format(none, saved)));
        return versions;
    }

    // The file for the current user data folder, loaded on first use for its path. When it cannot be read, its Problem
    // says why, reported once on standard error.
    private Loaded File()
    {
        string folder;
        try
        {
            folder = ServiceLookup.Get<IUserDataFolder>().Path;
        }
        catch (InvalidOperationException unresolved)
        {
            return Unreadable(history: null, unresolved.Message);
        }

        string path = System.IO.Path.Combine(folder, FileName);
        if (!loaded.TryGetValue(path, out Loaded? file))
        {
            file = Load(folder, path);
            loaded.Add(path, file);
        }

        return file;
    }

    // A file that cannot be read: reported once, and every setting passes through.
    private Loaded Unreadable(SettingsHistory? history, string problem)
    {
        ReportOnce($"Denice cannot read its settings, so every setting has its shipped value: {problem}");
        return new Loaded(history, new Dictionary<string, string>(StringComparer.Ordinal), problem);
    }

    // Changes the file; a file that cannot be read refuses the change with the reason.
    private string? Write(Action<Dictionary<string, string>> change)
    {
        IReadOnlyDictionary<string, SettingAnswer> changed;
        lock (gate)
        {
            Loaded file = File();
            if (file.Problem is { } problem)
            {
                return CannotSave(problem);
            }

            var values = new Dictionary<string, string>(file.Current, StringComparer.Ordinal);
            change(values);
            ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(FileName, SettingsYaml.Format(values, SavedSettings()));
            changed = file.Replace(values);
        }

        Report(changed);
        return null;
    }

    // Tells the settings door which settings changed, outside the lock, so a listener may read settings.
    private void Report(IReadOnlyDictionary<string, SettingAnswer> changed)
    {
        if (changed.Count > 0)
        {
            ServiceLookup.Get<ISettingsChanges>().Changed(Id, changed);
        }
    }

    private void ReportOnce(string line)
    {
        if (reported.Add(line))
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine(line);
        }
    }

    // Reads the values the file sets. A file that loads is added to the history; a file that cannot be read as valid is
    // replaced by the last known good version. A missing file is every setting passing through and is not saved: that is
    // version 0. A file that cannot be read at all is reported once and passes every setting through.
    private Loaded Load(string folder, string path)
    {
        var history = new SettingsHistory(folder);
        try
        {
            IFileReader reader = ServiceLookup.Get<IFileReader>();
            if (!reader.Exists(path))
            {
                return new Loaded(history, new Dictionary<string, string>(StringComparer.Ordinal), problem: null);
            }

            string text = reader.ReadAllText(path);
            IReadOnlyDictionary<string, string> set;
            try
            {
                set = SettingsYaml.Parse(text, path, SavedSettings());
            }
            catch (InvalidDataException broken)
            {
                return new Loaded(history, RestoreLastKnownGood(history, path, text, broken), problem: null);
            }

            history.Add(text);
            return new Loaded(history, set, problem: null);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return Unreadable(history, $"{path} cannot be read: {unreadable.Message}");
        }
    }

    // One loaded file: its history, the values it set when it loaded (the restart values), the values it sets now, and
    // why it cannot be read, when it cannot.
    private sealed class Loaded
    {
        internal Loaded(SettingsHistory? history, IReadOnlyDictionary<string, string> atStart, string? problem)
        {
            History = history;
            AtStart = atStart;
            Current = atStart;
            Problem = problem;
        }

        internal SettingsHistory? History { get; }

        internal IReadOnlyDictionary<string, string> AtStart { get; }

        internal IReadOnlyDictionary<string, string> Current { get; private set; }

        internal string? Problem { get; }

        // Makes `values` the current values and names every setting whose value in the file changed, with its value before
        // (pass through when the file did not set it).
        internal Dictionary<string, SettingAnswer> Replace(IReadOnlyDictionary<string, string> values)
        {
            Dictionary<string, SettingAnswer> changed = Current.Keys.Union(values.Keys, StringComparer.Ordinal)
                .Where(name => !string.Equals(Current.GetValueOrDefault(name), values.GetValueOrDefault(name), StringComparison.Ordinal))
                .ToDictionary(
                    name => name,
                    name => Current.TryGetValue(name, out string? was) ? SettingAnswer.Value(was) : SettingAnswer.PassThrough,
                    StringComparer.Ordinal);
            Current = new Dictionary<string, string>(values, StringComparer.Ordinal);
            return changed;
        }
    }
}
