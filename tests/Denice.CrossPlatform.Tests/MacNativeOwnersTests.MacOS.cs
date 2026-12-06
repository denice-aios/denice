// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Objective-C runtime owner's Foundation <c>NSLog</c> (<see cref="IObjectiveCRuntime.Log"/>, the audio diagnostics
/// build's log line) against the real operating system, on every macOS test leg.
/// </summary>
public sealed class MacNativeOwnersTests
{
    [Fact]
    public void TheRuntimeLogsALineWithFormatCharactersAsGiven()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = runtime.Call(runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            runtime.Log("DENICE native owner test: 100% of %@ is written as given");
        }
        finally
        {
            runtime.Release(pool);
        }

        Assert.Throws<ArgumentNullException>(() => runtime.Log(null!));
    }
}
