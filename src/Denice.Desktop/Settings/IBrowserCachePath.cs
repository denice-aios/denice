// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Settings;

/// <summary>Where the embedded browser keeps its local cache profile (<see cref="BrowserCachePath"/>).</summary>
internal interface IBrowserCachePath
{
    /// <summary>
    /// Gets the selected browser profile's folder: the user data folder's <c>Browser</c> folder, then the profile
    /// (<see cref="BrowserSettings.Profile"/>). Read at each use.
    /// </summary>
    /// <returns>The browser cache folder's absolute path.</returns>
    string CachePath();
}
