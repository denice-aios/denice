// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>An application page's readiness (<see cref="IBrowserDiagnostics.WhenPageReadyAsync"/>).</summary>
/// <param name="PageRevision">The page's revision.</param>
/// <param name="ReadyAt">When its page-input check answered, a <see cref="System.TimeProvider"/> timestamp.</param>
public sealed record PageReadiness(long PageRevision, long ReadyAt);
