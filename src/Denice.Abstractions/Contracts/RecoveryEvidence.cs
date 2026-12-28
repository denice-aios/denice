// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>What a component's matching wait observed (<see cref="IComponentDiagnostics.WaitAsync"/>).</summary>
/// <param name="Part">The component's part name, such as <c>webserver.application</c>.</param>
/// <param name="FailedAt">
/// When the watched target's loss was observed, a <see cref="System.TimeProvider"/> timestamp; <see langword="null"/> for a
/// wait without a crash.
/// </param>
/// <param name="ReadyAt">When the recovered component passed its last readiness check, a <see cref="System.TimeProvider"/> timestamp.</param>
/// <param name="PageRevision">The application-page revision that passed the checks.</param>
public sealed record RecoveryEvidence(string Part, long? FailedAt, long ReadyAt, long PageRevision);
