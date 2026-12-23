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
/// The Local provider: <c>settings.yaml</c> in the per-user Denice data folder (<see cref="IUserDataFolder"/>), outside
/// the install folder so updates never touch it. It accepts a setting whose <see cref="Setting.Storage"/> is
/// <see cref="SettingStorage.Local"/>, assigned or not, so an empty or missing file takes a first save. The file holds only
/// the settings that are assigned; a write validates the new complete content, writes it whole in one step, and publishes
/// the new current assignments only once the file is replaced, so a crash never leaves half a file and a refusal changes
/// nothing.
/// <para>
/// It loads the file once, before its first read or write, and again only when the file's path changes (as it does between
/// tests with different homes); hand edits are not watched and take effect at the next start. Reads return the current
/// assignments; the assignments it loaded stay private and only say whether an <see cref="SettingTiming.AtStartup"/>
/// setting is dirty (<see cref="ProviderAssignments"/>). No disk is touched until the first use.
/// </para>
/// <para>
/// A file that still holds retired or moved names (<see cref="SettingsYaml.RetiredNames"/>) is migrated as it loads: the
/// original is kept in a dated backup beside it, never overwriting one, then the file is saved again at once, through the
/// same writer, with only its accepted Local assignments, and one line on standard error names the removed settings and the
/// backup. When the backup or the save fails, that is reported, the original is left as it was, and the file is treated as
/// unreadable. A cleaned file loads with no migration.
/// </para>
/// <para>
/// A broken file is fixed through Denice, never by hand (rule 7, "Nothing ships in this project unless it can be fixed in
/// Settings."). Tim, pkg-d4e90c3ce176 broken-settings: "Restore from last known good. If last known good is original
/// (reset) then that is just version 0. Upon successful loads, the file is backed up (or checked to see if already is
/// then added). A rolling list is held (say 20) and we can revert back to the last setting that worked and was still
/// close to user preferene." So every successful load adds the file's text to the private <see cref="SettingsHistory"/>;
/// a file that cannot be read as valid is kept as <c>settings.yaml.broken</c> and replaced by the newest saved copy that
/// the migrated reader accepts (or by version 0, every default, when there is none), with one line on standard error
/// saying so. The copies stay as they were; a copy that held retired names is put back with only its accepted Local
/// assignments.
/// </para>
/// <para>
/// A file that cannot be read at all (the folder cannot be resolved, or reading fails) leaves every setting unassigned,
/// so the lower providers answer, and one line on standard error says why; a write into it is refused with the reason.
/// </para>
/// </summary>
internal sealed class SettingsFileProvider : IWritableSettingsProvider
{
    /// <summary>The settings file's name inside the per-user Denice data folder.</summary>
    internal const string FileName = "settings.yaml";

    /// <summary>The name a broken settings file is kept under, beside it.</summary>
    internal const string BrokenFileName = FileName + ".broken";

    /// <summary>The start of a migration backup's name, beside the settings file; the date and time follow.</summary>
    internal const string BackupPrefix = FileName + ".backup-";

    private const string BackupTimeFormat = "yyyyMMdd'T'HHmmss'Z'";

    // Loading may migrate or restore the file and adds to the history, so readers on different threads (the update check
    // at start, in the background, and the command in the foreground) take turns: a file is migrated or restored once.
    private readonly Lock gate = new();
    private readonly Dictionary<string, Loaded> loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> reported = new(StringComparer.Ordinal);
    private readonly Func<IReadOnlyList<Setting>> declarations;

    /// <summary>Initializes a new instance of the <see cref="SettingsFileProvider"/> class.</summary>
    /// <param name="declarations">Gets the settings its manager declares, in order; the file may hold the Local ones.</param>
    internal SettingsFileProvider(Func<IReadOnlyList<Setting>> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        this.declarations = declarations;
    }

    /// <inheritdoc />
    public SettingsProviderId Id => SettingsSources.Local;

    /// <inheritdoc />
    public bool Accepts(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return setting.Storage == SettingStorage.Local;
    }

    /// <inheritdoc />
    public SettingAssignment Read(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            Loaded file = File();
            return file.Problem is null ? file.Assignments.Read(setting) : SettingAssignment.Unassigned;
        }
    }

    /// <inheritdoc />
    public bool IsDirty(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            Loaded file = File();
            return file.Problem is null && file.Assignments.IsDirty(setting);
        }
    }

    /// <inheritdoc />
    public string? Write(Setting setting, SettingAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            Loaded file = File();
            if (file.Problem is { } problem)
            {
                return CannotSave(problem);
            }

            Dictionary<string, object?> next = file.Assignments.With(setting, assignment);
            if (Save(next) is { } failed)
            {
                return CannotSave(failed);
            }

            file.Assignments.Publish(next);
            return null;
        }
    }

    private static string CannotSave(string problem) => $"Denice cannot save settings: {problem}";

    // Every version automatic recovery can put back, newest first: each saved copy the migrated reader still accepts
    // (numbered from 1), then version 0, every default.
    private static List<SettingsCandidate> Candidates(SettingsHistory history, IReadOnlyList<Setting> local)
    {
        var versions = new List<SettingsCandidate>();
        foreach (SettingsHistoryEntry entry in history.Entries())
        {
            string text = SettingsHistory.Read(entry);
            SettingsFileContent content;
            try
            {
                content = SettingsYaml.Parse(text, entry.Path, local);
            }
            catch (InvalidDataException)
            {
                // A copy that no longer reads as valid settings (changed by hand, or a setting that no longer exists)
                // is not offered.
                continue;
            }

            string restored = content.Retired.Count == 0 ? text : SettingsYaml.Format(content.Values, local);
            versions.Add(new SettingsCandidate(content, restored, Describe(versions.Count + 1, entry.Saved, content.Values, local)));
        }

        var none = new SettingsFileContent(new Dictionary<string, object?>(StringComparer.Ordinal), []);
        versions.Add(new SettingsCandidate(none, SettingsYaml.Format(none.Values, local), Describe(0, null, none.Values, local)));
        return versions;
    }

    // A version as one line: version 1 (saved 2026-11-17 09:30:00 UTC; browser.debugPort: 9222).
    private static string Describe(int number, DateTimeOffset? when, IReadOnlyDictionary<string, object?> values, IReadOnlyList<Setting> local)
    {
        string saved = when is { } at
            ? "saved " + at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "the original";
        string settings = values.Count == 0
            ? "every default"
            : string.Join(", ", local.Where(setting => values.ContainsKey(setting.Name)).Select(setting => $"{setting.Name}: {setting.Format(values[setting.Name]) ?? "null"}"));
        return $"version {number} ({saved}; {settings})";
    }

    // A backup name beside the file, dated now, that no file has: a counter follows the date when one already does.
    private static string NewBackupName(string folder)
    {
        string dated = BackupPrefix + ServiceLookup.Get<TimeProvider>().GetUtcNow().UtcDateTime.ToString(BackupTimeFormat, CultureInfo.InvariantCulture);
        IFileReader reader = ServiceLookup.Get<IFileReader>();
        string name = dated;
        int counter = 0;
        while (reader.Exists(System.IO.Path.Combine(folder, name)))
        {
            counter++;
            name = string.Create(CultureInfo.InvariantCulture, $"{dated}-{counter}");
        }

        return name;
    }

    // Keeps the broken text as settings.yaml.broken (so nothing the user wrote is lost), puts the newest saved copy (or
    // version 0) in its place, and says so in one line on standard error.
    private static IReadOnlyDictionary<string, object?> RestoreLastKnownGood(
        SettingsHistory history, IReadOnlyList<Setting> local, string path, string brokenText, InvalidDataException broken)
    {
        SettingsCandidate lastKnownGood = Candidates(history, local)[0];
        IUserDataFolder folder = ServiceLookup.Get<IUserDataFolder>();
        folder.WriteTextAtomically(BrokenFileName, brokenText);
        folder.WriteTextAtomically(FileName, lastKnownGood.Text);
        ServiceLookup.Get<IConsole>().ErrorWriteLine(
            $"The settings file was broken: {broken.Message} Denice restored settings {lastKnownGood.Description}; the broken file is kept at {path + ".broken"}.");
        return lastKnownGood.Content.Values;
    }

    // Writes the file's new complete text in one step; the reason when it cannot be written.
    private string? Save(IReadOnlyDictionary<string, object?> values)
    {
        try
        {
            ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(FileName, SettingsYaml.Format(values, LocalSettings()));
            return null;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            return failed.Message;
        }
    }

    // The Local settings the file may hold, in the order they are declared.
    private List<Setting> LocalSettings() => [.. declarations().Where(setting => setting.Storage == SettingStorage.Local)];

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
            return Unreadable(unresolved.Message);
        }

        string path = System.IO.Path.Combine(folder, FileName);
        if (!loaded.TryGetValue(path, out Loaded? file))
        {
            file = Load(folder, path);
            loaded.Add(path, file);
        }

        return file;
    }

    // A file that cannot be read: reported once, and every setting is unassigned.
    private Loaded Unreadable(string problem)
    {
        ReportOnce($"Denice cannot read its settings, so every setting has its shipped value: {problem}");
        return new Loaded(new Dictionary<string, object?>(StringComparer.Ordinal), problem);
    }

    private void ReportOnce(string line)
    {
        if (reported.Add(line))
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine(line);
        }
    }

    // Reads the values the file assigns. A file that loads is added to the history; one that holds retired names is
    // migrated first; one that cannot be read as valid is replaced by the last known good version. A missing file is every
    // setting unassigned and is not saved: that is version 0. A file that cannot be read at all is reported once and
    // leaves every setting unassigned.
    private Loaded Load(string folder, string path)
    {
        var history = new SettingsHistory(folder);
        List<Setting> local = LocalSettings();
        try
        {
            IFileReader reader = ServiceLookup.Get<IFileReader>();
            if (!reader.Exists(path))
            {
                return new Loaded(new Dictionary<string, object?>(StringComparer.Ordinal), problem: null);
            }

            string text = reader.ReadAllText(path);
            SettingsFileContent content;
            try
            {
                content = SettingsYaml.Parse(text, path, local);
            }
            catch (InvalidDataException broken)
            {
                return new Loaded(RestoreLastKnownGood(history, local, path, text, broken), problem: null);
            }

            if (content.Retired.Count > 0)
            {
                if (Migrate(folder, path, text, content) is { } failed)
                {
                    return Unreadable(failed);
                }

                text = SettingsYaml.Format(content.Values, local);
            }

            history.Add(text);
            return new Loaded(content.Values, problem: null);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return Unreadable($"{path} cannot be read: {unreadable.Message}");
        }
    }

    // Keeps the original text in a new dated backup beside the file, then saves the accepted Local assignments in its
    // place through the normal writer, and says so in one line on standard error; the reason when either fails, with the
    // original left as it was.
    private string? Migrate(string folder, string path, string original, SettingsFileContent content)
    {
        string removed = string.Join(", ", content.Retired);
        string backup;
        try
        {
            backup = NewBackupName(folder);
            ServiceLookup.Get<IUserDataFolder>().WriteTextAtomically(backup, original);
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            return $"{path} holds settings Denice no longer keeps there ({removed}), and its backup could not be written: {failed.Message}";
        }

        if (Save(content.Values) is { } notSaved)
        {
            return $"{path} holds settings Denice no longer keeps there ({removed}), and it could not be saved without them: {notSaved}";
        }

        ServiceLookup.Get<IConsole>().ErrorWriteLine(
            $"Denice removed settings it no longer keeps in {path}: {removed}. The original file is kept at {System.IO.Path.Combine(folder, backup)}.");
        return null;
    }

    // One loaded file: its assignments, and why it cannot be read, when it cannot.
    private sealed class Loaded
    {
        internal Loaded(IReadOnlyDictionary<string, object?> assignments, string? problem)
        {
            Assignments = new ProviderAssignments(assignments);
            Problem = problem;
        }

        internal ProviderAssignments Assignments { get; }

        internal string? Problem { get; }
    }
}
