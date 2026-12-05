// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The real host's VALUES the fakes seed themselves from: process and OS architecture, the home directory, the temp root,
/// the file system's case rule and the directory separator. They are read once from production's services, whatever test
/// layer is current, and kept as plain values, never as a service.
/// </summary>
/// <param name="Process">The process architecture.</param>
/// <param name="Os">The operating system architecture.</param>
/// <param name="Home">The home directory.</param>
/// <param name="Temp">The temp root.</param>
/// <param name="CaseSensitive">Whether the file system is case-sensitive.</param>
/// <param name="Separator">The directory separator.</param>
// LayoutKind.Auto (MA0008): a managed-only value holder, never used for interop.
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RealHost(
    Architecture Process, Architecture Os, string Home, string Temp, bool CaseSensitive, char Separator)
{
    /// <summary>
    /// Gets the real host's values, read once.
    /// </summary>
    internal static RealHost Values { get; } = Read();

    /// <summary>
    /// Reads the values on a thread that carries no test layer: production's services get what they use with Get as they
    /// run, so read inside a test's layer they would get that test's fakes (or fail by name) instead of the real host's.
    /// </summary>
    private static RealHost Read()
    {
        TestLookup.StartProduction();
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(ReadProduction).GetAwaiter().GetResult();
        }
    }

    private static RealHost ReadProduction()
    {
        IEnvironment environment = ServiceLookup.Process.Production<IEnvironment>();
        IPlatformFileSystem platform = ServiceLookup.Process.Production<IPlatformFileSystem>();
        string home = environment.GetHomeDirectory();
        return new RealHost(
            environment.GetProcessArchitecture(),
            environment.GetOSArchitecture(),
            home,
            environment.GetTempDirectory(),
            platform.IsCaseSensitive(home),
            platform.DirectorySeparator);
    }
}
