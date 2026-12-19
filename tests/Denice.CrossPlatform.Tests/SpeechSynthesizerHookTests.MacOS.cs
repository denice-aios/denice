// Copyright (c) Denice.ai. All rights reserved.

using System.Reflection;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The AVSpeechSynthesizer hook undoes everything it installed when its layer ends, through the Objective-C runtime of
/// that layer: a test's fake runtime gets every release, never the real runtime, which would act on the fake's values.
/// </summary>
public sealed class SpeechSynthesizerHookTests
{
    private const nint SpeechClass = 0x1000;
    private const nint DelegateClass = 0x7000;
    private const nint BufferBlock = 0xB001;
    private const nint MarkerBlock = 0xB002;

    // The entries the fake runtime says it replaced, and the originals they had.
    private static ReplacedMethod[] Replaced { get; } = [new(0x5001, 0x6001), new(0x5002, 0x6002)];

    [Fact]
    public void EndingTheLayer_UndoesTheInstall_SoTheHookCanBeInstalledAgain()
    {
        RecordingFake runtime = FakeRuntime();
        TestLayer layer = Begin(runtime);
        _ = ServiceLookup.Get<ISpeechSynthesizerHook>().Install(DispatchProxy.Create<ISpeechSynthesizerTarget, RecordingFake>());

        layer.Dispose();

        Assert.Equal(Replaced, (IEnumerable<ReplacedMethod>)Assert.Single(runtime.CallsTo(nameof(IObjectiveCRuntime.RestoreMethods)))[0]!);
        Assert.Contains(runtime.CallsTo(nameof(IObjectiveCRuntime.Release)), arguments => (nint)arguments[0]! == DelegateClass + 0x11);
        Assert.Equal([BufferBlock, MarkerBlock], runtime.CallsTo(nameof(IObjectiveCRuntime.FreeGlobalBlock)).Select(arguments => (nint)arguments[0]!));

        using TestLayer again = Begin(FakeRuntime());
        _ = ServiceLookup.Get<ISpeechSynthesizerHook>().Install(DispatchProxy.Create<ISpeechSynthesizerTarget, RecordingFake>());
    }

    private static TestLayer Begin(RecordingFake runtime) => TestLookup.Begin(Unfaked.Production)
        .Use<IObjectiveCRuntime>((IObjectiveCRuntime)(object)runtime)
        .Shared<ISpeechSynthesizerHook>(_ => new SpeechSynthesizerHook());

    // A runtime that has the AVSpeechSynthesizer class, makes objects (alloc adds 1, init adds 0x10), dispatches each
    // selector to whatever ReplaceMethods last put there, and hands out known block values.
    private static RecordingFake FakeRuntime()
    {
        var runtime = (RecordingFake)(object)DispatchProxy.Create<IObjectiveCRuntime, RecordingFake>();
        var dispatched = new Dictionary<nint, nint>();
        var blocks = new Queue<nint>([BufferBlock, MarkerBlock]);
        runtime.Answer = (name, arguments) => name switch
        {
            nameof(IObjectiveCRuntime.Class) => string.Equals((string)arguments[0]!, "AVSpeechSynthesizer", StringComparison.Ordinal) ? SpeechClass : (nint)0,
            nameof(IObjectiveCRuntime.Selector) => (nint)(0x100 + ((string)arguments[0]!).Length),
            nameof(IObjectiveCRuntime.InstanceMethod) => (nint)0x4000,
            nameof(IObjectiveCRuntime.AllocateClass) => DelegateClass,
            nameof(IObjectiveCRuntime.AddMethod) => true,
            nameof(IObjectiveCRuntime.Call) when arguments.Length == 2 && arguments[1] is "alloc" => (nint)arguments[0]! + 1,
            nameof(IObjectiveCRuntime.Call) when arguments.Length == 2 && arguments[1] is "init" => (nint)arguments[0]! + 0x10,
            nameof(IObjectiveCRuntime.MethodImplementation) => dispatched.GetValueOrDefault((nint)arguments[1]!, 0x3000),
            nameof(IObjectiveCRuntime.ReplaceMethods) => Replace((IReadOnlyList<MethodReplacement>)arguments[1]!, dispatched),
            nameof(IObjectiveCRuntime.GlobalBlock) => blocks.Dequeue(),
            _ => null,
        };
        return runtime;
    }

    private static ReplacedMethod[] Replace(IReadOnlyList<MethodReplacement> replacements, Dictionary<nint, nint> dispatched)
    {
        foreach (MethodReplacement replacement in replacements)
        {
            dispatched[replacement.Selector] = replacement.Implementation;
        }

        return Replaced;
    }
}
