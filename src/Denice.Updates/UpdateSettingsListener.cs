// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Updates;

/// <summary>
/// Restarts the update loop's wait when <c>updates.checkIntervalHours</c> or <c>updates.enabled</c> changes while Denice
/// runs, so the new interval or switch counts from the change instead of after the wait under way. It stores nothing and
/// fetches <see cref="UpdateWaits"/> at use.
/// </summary>
internal sealed class UpdateSettingsListener : ISettingsListener
{
    /// <summary>Initializes a new instance of the <see cref="UpdateSettingsListener"/> class.</summary>
    internal UpdateSettingsListener()
    {
    }

    /// <inheritdoc />
    public void Changed(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting == UpdateSettings.CheckInterval || setting == UpdateSettings.Enabled)
        {
            ServiceLookup.Get<UpdateWaits>().Restart();
        }
    }
}
