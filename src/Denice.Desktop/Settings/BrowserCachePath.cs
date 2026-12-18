// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Settings;

/// <summary>
/// The <see cref="IBrowserCachePath"/>: the user data folder and the profile setting come from the lookup at each use. Made
/// only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed class BrowserCachePath : IBrowserCachePath
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BrowserCachePath"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal BrowserCachePath()
    {
    }

    /// <inheritdoc />
    public string CachePath() =>
        Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", ServiceLookup.Get<ISettings>().Read(BrowserSettings.Profile));
}
