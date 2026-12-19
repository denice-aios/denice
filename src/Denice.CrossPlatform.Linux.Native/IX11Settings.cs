// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The desktop's XSETTINGS, read on a display connection of their own: the settings manager's published bytes, and
/// whether they may have changed (the manager's property changed or it went away, or a new manager announced itself).
/// Main thread only.
/// </summary>
public interface IX11Settings
{
    /// <summary>Opens a connection that watches the default screen's settings manager, until <see cref="CloseWatch"/>.</summary>
    /// <returns>The watch.</returns>
    /// <exception cref="InvalidOperationException">No X server answers.</exception>
    Handle OpenWatch();

    /// <summary>
    /// Reads the manager's <c>_XSETTINGS_SETTINGS</c> bytes under a server grab, so the manager cannot go away between the
    /// requests, and watches that manager for changes.
    /// </summary>
    /// <param name="watch">The watch.</param>
    /// <returns>The bytes, or <see langword="null"/> when no manager runs or it publishes none.</returns>
    byte[]? Read(Handle watch);

    /// <summary>Drains the watch's pending events.</summary>
    /// <param name="watch">The watch.</param>
    /// <returns>Whether any arrived, which means the settings may have changed.</returns>
    bool TakeChange(Handle watch);

    /// <summary>Closes a watch's display connection.</summary>
    /// <param name="watch">The watch <see cref="OpenWatch"/> opened.</param>
    void CloseWatch(Handle watch);
}
