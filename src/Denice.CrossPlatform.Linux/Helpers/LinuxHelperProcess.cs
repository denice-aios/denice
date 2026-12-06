// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Helpers;

/// <summary>
/// One running bundled helper, a child process with piped standard input and output; its standard error is DENICE's. This
/// is the one class that may start a process (DN0011 allows it only in the IHelperProcess class of the Linux library): it
/// starts only the helper file <see cref="LinuxHelperProcesses"/> has resolved from the installation's helper directory.
/// </summary>
internal sealed class LinuxHelperProcess : IHelperProcess
{
    private readonly Process _process;

    /// <summary>Initializes a new instance of the <see cref="LinuxHelperProcess"/> class over a started helper; made only
    /// by the <see cref="HelperProcessMaker"/> registered in <see cref="Registration.Register"/>.</summary>
    /// <param name="process">The started helper, from <see cref="Launch"/>.</param>
    internal LinuxHelperProcess(Process process)
    {
        _process = process;
        Input = process.StandardInput.BaseStream;
        Output = process.StandardOutput.BaseStream;
    }

    /// <inheritdoc />
    public Stream Input { get; }

    /// <inheritdoc />
    public Stream Output { get; }

    /// <inheritdoc />
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    /// <inheritdoc />
    public void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The helper had already exited.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Kill();
        _process.WaitForExit();
        Input.Dispose();
        Output.Dispose();
        _process.Dispose();
    }

    /// <summary>Starts a resolved helper file.</summary>
    /// <param name="path">The helper file's full path in the installation's helper directory.</param>
    /// <param name="arguments">Its arguments, passed as they are, with no shell.</param>
    /// <returns>The running helper's process.</returns>
    internal static Process Launch(string path, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start) ?? throw new InvalidOperationException($"The helper {path} did not start.");
    }
}
