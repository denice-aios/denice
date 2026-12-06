// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A desktop run's whole end as the CLI makes it: the run, which closes the browser and finishes the recording, then the
/// desktop's shutdown (CEF's, and the release of the mixer, frames and window), also when the run throws.
/// </summary>
internal static class DesktopRunEnd
{
    /// <summary>Runs the desktop, then shuts it down.</summary>
    /// <param name="desktop">The desktop.</param>
    /// <param name="run">Runs the desktop and returns its exit code.</param>
    /// <returns>The run's exit code, or the shutdown's when the run's is zero.</returns>
    internal static int RunAndShutDown(this IPlatformDesktop desktop, Func<IPlatformDesktop, int> run)
    {
        int exit = 1;
        try
        {
            exit = run(desktop);
        }
        finally
        {
            int released = desktop.Shutdown();
            exit = exit == 0 ? released : exit;
        }

        return exit;
    }
}
