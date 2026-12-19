// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// What ending a layer disposed: how many services it disposed, each once however many registrations handed it out, each
/// it kept undisposed because a hold said so (<see cref="IShutdownHold"/>), and every Dispose that threw. A Dispose that
/// throws does not stop the others; it is listed here instead.
/// </summary>
/// <param name="Disposed">How many services were disposed, the ones whose Dispose threw included.</param>
/// <param name="Kept">Each service kept undisposed, with why, in the order they would have been disposed.</param>
/// <param name="Failures">Each service whose Dispose threw, in the order they were disposed.</param>
public sealed record ServiceDisposal(int Disposed, IReadOnlyList<KeptService> Kept, IReadOnlyList<DisposeFailure> Failures);
