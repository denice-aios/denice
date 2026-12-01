// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Objective-C runtime owner's Foundation <c>NSLog</c> (<see cref="IObjectiveCRuntime.Log"/>, the audio diagnostics
/// build's log line) against the real operating system, on every macOS test leg.
/// </summary>
public sealed class MacNativeOwnersTests
{
    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;

    [Fact]
    public void TheRuntimeLogsALineWithFormatCharactersAsGiven()
    {
        nint pool = Runtime.Call(Runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            Runtime.Log("DENICE native owner test: 100% of %@ is written as given");
        }
        finally
        {
            Runtime.Release(pool);
        }

        Assert.Throws<ArgumentNullException>(() => Runtime.Log(null!));
    }
}
