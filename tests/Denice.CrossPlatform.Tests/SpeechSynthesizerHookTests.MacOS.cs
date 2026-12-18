// Copyright (c) Denice.ai. All rights reserved.

using System.Reflection;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The AVSpeechSynthesizer hook frees its blocks through the Objective-C runtime of the layer that built it when that layer
/// ends: a test's fake runtime gets the frees, never the real runtime, which would free the fake's pointers and end the
/// process.
/// </summary>
public sealed class SpeechSynthesizerHookTests
{
    [Fact]
    public void EndingTheLayer_FreesTheHooksBlocksThroughThatLayersRuntime()
    {
        IObjectiveCRuntime runtime = DispatchProxy.Create<IObjectiveCRuntime, RecordingObjectiveCRuntime>();
        var recording = (RecordingObjectiveCRuntime)runtime;
        TestLayer layer = TestLookup.Begin(Unfaked.Production)
            .Use<IObjectiveCRuntime>(runtime)
            .Shared<ISpeechSynthesizerHook>(_ => new SpeechSynthesizerHook());
        _ = ServiceLookup.Get<ISpeechSynthesizerHook>();

        layer.Dispose();

        Assert.Equal([nameof(IObjectiveCRuntime.FreeGlobalBlock), nameof(IObjectiveCRuntime.FreeGlobalBlock)], recording.Calls);
    }
}
