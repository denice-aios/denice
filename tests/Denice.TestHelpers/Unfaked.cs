// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.TestHelpers;

/// <summary>
/// What a test layer does when code asks for a service the test did not fake. The test always chooses; there is no
/// default (Tim, fall-through "explicit": the test must choose: fail by name, or fall through to production).
/// </summary>
public enum Unfaked
{
    /// <summary>Asking for a service the test did not fake fails, naming the service.</summary>
    Fail,

    /// <summary>A service the test did not fake is the one production registers, exactly as the app gets it.</summary>
    Production,
}
