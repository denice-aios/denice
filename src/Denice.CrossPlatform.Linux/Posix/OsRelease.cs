// Copyright (c) Denice.ai. All rights reserved.

using System.Text;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The os-release file (os-release(5)): <c>/etc/os-release</c>, or <c>/usr/lib/os-release</c> when the first is absent.
/// Each line is <c>KEY=value</c>; a value may be in double quotes (with <c>\</c> escapes) or single quotes; blank lines
/// and <c>#</c> comments are skipped.
/// </summary>
internal static class OsRelease
{
    /// <summary>The preferred os-release file.</summary>
    internal const string EtcPath = "/etc/os-release";

    /// <summary>The os-release file a system without <see cref="EtcPath"/> has.</summary>
    internal const string UsrLibPath = "/usr/lib/os-release";

    /// <summary>The OS name, such as <c>Ubuntu</c>.</summary>
    internal const string Name = "NAME";

    /// <summary>The version number, such as <c>24.04</c>.</summary>
    internal const string VersionId = "VERSION_ID";

    /// <summary>The release code name, such as <c>noble</c>.</summary>
    internal const string VersionCodename = "VERSION_CODENAME";

    /// <summary>The build, rarely set.</summary>
    internal const string BuildId = "BUILD_ID";

    private const string FileName = "os-release";

    /// <summary>Reads the os-release file's keys.</summary>
    /// <param name="files">The system files.</param>
    /// <returns>The os-release keys, each as a fact.</returns>
    internal static KeyValueFacts Read(SystemFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return KeyValueFacts.From(files.ReadFirst(EtcPath, UsrLibPath), FileName, Parse);
    }

    /// <summary>Parses os-release text into its keys and values.</summary>
    /// <param name="text">The file's text.</param>
    /// <returns>Each key and its unquoted value, in file order.</returns>
    internal static IEnumerable<KeyValuePair<string, string>> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<KeyValuePair<string, string>> pairs = [];
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (line.Length > 0 && line[0] != '#' && equals > 0)
            {
                pairs.Add(new KeyValuePair<string, string>(line[..equals].Trim(), Unquote(line[(equals + 1)..].Trim())));
            }
        }

        return pairs;
    }

    // A double-quoted value keeps the character after each backslash; a single-quoted value is taken as it is.
    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
        {
            return value[1..^1];
        }

        if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
        {
            return value;
        }

        StringBuilder unquoted = new(value.Length);
        bool escaped = false;
        foreach (char character in value[1..^1])
        {
            if (character == '\\' && !escaped)
            {
                escaped = true;
                continue;
            }

            unquoted.Append(character);
            escaped = false;
        }

        return unquoted.ToString();
    }
}
