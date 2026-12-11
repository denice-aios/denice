// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// How a provider tells the settings door that some of its values changed (settings-listeners; Tim: "And I approve the
/// listner pattern."): the settings.yaml provider after a write or a restore, the command-line provider when its values
/// are applied, the test provider after a test's instructions change. There are no C# events: the provider fetches this
/// at the moment of the change and calls it on the same flow of work, which then calls every registered
/// <see cref="ISettingsListener"/> that flow sees.
/// </summary>
internal interface ISettingsChanges
{
    /// <summary>Reports that a provider's values for some settings changed.</summary>
    /// <param name="provider">The provider whose values changed.</param>
    /// <param name="before">The name of each setting that changed in it, with the provider's own value for it before the
    /// change (pass through when it had none), so the door can tell whether the value code reads changed.</param>
    /// <exception cref="System.InvalidOperationException">A name is not a registered setting; names the provider and the
    /// name.</exception>
    void Changed(SettingsProviderId provider, IReadOnlyDictionary<string, SettingAnswer> before);
}
