// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Settings;

/// <summary>
/// The <see cref="IBrowserCachePath"/>: the user data folder comes from the lookup at each use, and the profile is the fixed
/// <c>default</c>. Made only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed class BrowserCachePath : IBrowserCachePath
{
    // The browser cache profile's folder name, under the user data folder's Browser folder.
    private const string ProfileName = "default";

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowserCachePath"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal BrowserCachePath()
    {
    }

    /// <inheritdoc />
    public string CachePath() =>
        Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", ProfileName);
}
