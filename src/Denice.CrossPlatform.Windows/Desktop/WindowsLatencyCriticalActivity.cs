// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows <see cref="ILatencyCriticalActivity"/>: Windows has no process state like macOS's App Nap that stretches a
/// process's waits while it is in the background, so there is nothing to begin. Made only in the assembly's Register
/// method.
/// </summary>
internal sealed class WindowsLatencyCriticalActivity : ILatencyCriticalActivity
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsLatencyCriticalActivity"/> class. Made only in the assembly's
    /// Register method.
    /// </summary>
    internal WindowsLatencyCriticalActivity()
    {
    }

    /// <inheritdoc />
    public string Begin() => "none: Windows has no App Nap";

    /// <inheritdoc />
    public void Finish()
    {
        // Nothing was begun.
    }
}
