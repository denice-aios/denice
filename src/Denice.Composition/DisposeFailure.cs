// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// A service whose Dispose threw when its layer ended.
/// </summary>
/// <param name="Service">The service's own type.</param>
/// <param name="Error">What its Dispose threw.</param>
public sealed record DisposeFailure(Type Service, Exception Error);
