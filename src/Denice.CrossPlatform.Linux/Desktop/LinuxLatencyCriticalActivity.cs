// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux <see cref="ILatencyCriticalActivity"/>: Linux has no process state like macOS's App Nap that stretches a
/// process's waits while it is in the background, so there is nothing to begin. Made only in the assembly's Register
/// method.
/// </summary>
internal sealed class LinuxLatencyCriticalActivity : ILatencyCriticalActivity
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxLatencyCriticalActivity"/> class. Made only in the assembly's
    /// Register method.
    /// </summary>
    internal LinuxLatencyCriticalActivity()
    {
    }

    /// <inheritdoc />
    public string Begin() => "none: Linux has no App Nap";

    /// <inheritdoc />
    public void Finish()
    {
        // Nothing was begun.
    }
}
