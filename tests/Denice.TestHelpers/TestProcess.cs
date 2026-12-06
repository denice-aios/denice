// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Denice.TestHelpers;

/// <summary>
/// The test-only process owner: the one class outside the product's Linux helper owner that may use
/// <c>System.Diagnostics.Process</c> (DN0011 allows it only in the class implementing <see cref="ITestProcess"/>, compiled
/// into Denice.TestHelpers, and DN0018 keeps every shipping assembly from referencing this assembly). Test fixtures start
/// their own processes through <see cref="Start"/>. Its constructor is private and it is handed out only as its
/// interface.
/// </summary>
public sealed class TestProcess : ITestProcess
{
    private readonly Process _process;
    private readonly Stream? _input;
    private readonly Stream? _output;
    private readonly Stream? _error;

    private TestProcess(Process process, TestProcessStart start)
    {
        _process = process;
        _input = start.RedirectInput ? process.StandardInput.BaseStream : null;
        _output = start.RedirectOutput ? process.StandardOutput.BaseStream : null;
        _error = start.RedirectError ? process.StandardError.BaseStream : null;
    }

    /// <inheritdoc />
    public int Id => _process.Id;

    /// <inheritdoc />
    public bool HasExited => _process.HasExited;

    /// <inheritdoc />
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    /// <inheritdoc />
    public Stream StandardInput => _input ?? throw NotRedirected(nameof(TestProcessStart.RedirectInput));

    /// <inheritdoc />
    public Stream StandardOutput => _output ?? throw NotRedirected(nameof(TestProcessStart.RedirectOutput));

    /// <inheritdoc />
    public Stream StandardError => _error ?? throw NotRedirected(nameof(TestProcessStart.RedirectError));

    /// <summary>Starts a process for a test fixture.</summary>
    /// <param name="start">The executable, its arguments, the environment it must not see and the environment it is given, and which streams are redirected.</param>
    /// <returns>The running process.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The executable could not be started, for example because it is not installed.</exception>
    public static ITestProcess Start(TestProcessStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (string.IsNullOrEmpty(start.Executable) || start.Arguments is null || start.RemovedEnvironment is null)
        {
            throw new ArgumentException("A test process needs an executable, its arguments and the environment it must not see.", nameof(start));
        }

        var info = new ProcessStartInfo(start.Executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = start.RedirectInput,
            RedirectStandardOutput = start.RedirectOutput,
            RedirectStandardError = start.RedirectError,
        };
        foreach (string argument in start.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (string name in start.RemovedEnvironment)
        {
            _ = info.Environment.Remove(name);
        }

        foreach ((string name, string value) in start.AddedEnvironment)
        {
            info.Environment[name] = value;
        }

        Process process = Process.Start(info) ?? throw new InvalidOperationException($"{start.Executable} did not start.");
        return new TestProcess(process, start);
    }

    /// <inheritdoc />
    public async Task<int> WaitForExitAsync(TimeSpan bound, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        await _process.WaitForExitAsync().WaitAsync(bound, clock).ConfigureAwait(false);
        return _process.ExitCode;
    }

    /// <inheritdoc />
    public void Kill(bool entireTree) => _process.Kill(entireTree);

    /// <inheritdoc />
    public void Dispose() => _process.Dispose();

    private static InvalidOperationException NotRedirected(string flag) =>
        new($"This stream was not redirected; start the process with {flag} set.");
}
