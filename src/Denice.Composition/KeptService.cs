// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// A service its layer kept undisposed when it ended, because an <see cref="IShutdownHold"/> said so.
/// </summary>
/// <param name="Service">The service's own type.</param>
/// <param name="Reason">Why it was kept, as the hold gave it.</param>
public sealed record KeptService(Type Service, string Reason);
