// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// A service that was built, and every service type its factory needed, directly or through others. The needs decide
/// where a <see cref="Registrar.Shared{T}"/> is kept, and whether a kept one may be handed out from a higher layer.
/// </summary>
internal sealed class Built
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Built"/> class.
    /// </summary>
    /// <param name="instance">The service.</param>
    /// <param name="needs">Every service type its factory needed, directly or through others.</param>
    internal Built(object instance, IReadOnlySet<Type> needs)
    {
        Instance = instance;
        Needs = needs;
    }

    /// <summary>
    /// Gets the service.
    /// </summary>
    internal object Instance { get; }

    /// <summary>
    /// Gets every service type its factory needed, directly or through others.
    /// </summary>
    internal IReadOnlySet<Type> Needs { get; }
}
