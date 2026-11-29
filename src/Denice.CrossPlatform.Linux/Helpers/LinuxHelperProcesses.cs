// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Helpers;

/// <summary>
/// Starts DENICE's own bundled Linux helpers (linux-speech-route). A helper is named, never given as a path: only a name in
/// <see cref="Bundled"/> is accepted, and only from the installation's helper directory (<see cref="DirectoryName"/> beside
/// the application). Any other name, including one with a path in it, and a bundled helper that is not installed are refused
/// before anything starts. No helper is shipped yet, so in a normal installation every start is refused.
/// </summary>
internal sealed partial class LinuxHelperProcesses : IPlatformHelperProcesses
{
    /// <summary>The installation's helper directory, beside the application.</summary>
    internal const string DirectoryName = "helpers";

    /// <summary>The names of DENICE's own helpers; nothing else may be started.</summary>
    internal static readonly IReadOnlyList<string> Bundled = ["denice-speech"];

    private readonly string _directory;
    private readonly IFileReader _files;
    private readonly Func<string, IReadOnlyList<string>, IHelperProcess> _launch;

    private LinuxHelperProcesses(string directory, IFileReader files, Func<string, IReadOnlyList<string>, IHelperProcess> launch)
    {
        _directory = directory;
        _files = files;
        _launch = launch;
    }

    /// <inheritdoc />
    public IHelperProcess Start(string helper, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(helper);
        ArgumentNullException.ThrowIfNull(arguments);
        if (!Bundled.Contains(helper, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{helper}' is not one of DENICE's bundled helpers.", nameof(helper));
        }

        if (arguments.Any(argument => argument is null))
        {
            throw new ArgumentException("A helper argument is null.", nameof(arguments));
        }

        string path = Path.Combine(_directory, helper);
        if (!_files.Exists(path))
        {
            throw new FileNotFoundException($"The bundled helper '{helper}' is not installed at {path}.", path);
        }

        return _launch(path, [.. arguments]);
    }

    /// <summary>Creates the helper starter over a helper directory and the launcher that starts a resolved helper file.</summary>
    /// <param name="directory">The helper directory.</param>
    /// <param name="files">The file system the helper's presence is checked in.</param>
    /// <param name="launch">Starts the helper file at a full path with its arguments.</param>
    /// <returns>The helper starter.</returns>
    internal static IPlatformHelperProcesses Create(string directory, IFileSystem files, Func<string, IReadOnlyList<string>, IHelperProcess> launch)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(launch);
        return new LinuxHelperProcesses(directory, files.GetFileReader(), launch);
    }
}
