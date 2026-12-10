// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Code that reacts when a setting's value changes while Denice runs. Register one with
/// <c>r.Add&lt;ISettingsListener&gt;(...)</c>; after a change <see cref="ISettings"/> calls every registered listener. A
/// listener stores nothing and fetches the services it needs at use. There are no C# events, so nothing has to be
/// unsubscribed: a test layer's listener is gone when the layer ends.
/// </summary>
public interface ISettingsListener
{
    /// <summary>Called after the value code reads for a setting changed. Not called for a restart setting (its change
    /// waits for the restart) or when a higher provider overrides the change.</summary>
    /// <param name="setting">The setting whose value changed; a listener ignores settings it does not use.</param>
    void Changed(Setting setting);
}
