// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Updates;

/// <summary>The settings Updates declares (<see cref="UpdateSettings"/>), registered in its <see cref="Registration"/>.</summary>
internal sealed class UpdateSettingDeclarations : ISettingDeclarations
{
    /// <summary>Initializes a new instance of the <see cref="UpdateSettingDeclarations"/> class.</summary>
    internal UpdateSettingDeclarations()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<Setting> Settings { get; } = [UpdateSettings.Enabled, UpdateSettings.Channel, UpdateSettings.CheckInterval];
}
