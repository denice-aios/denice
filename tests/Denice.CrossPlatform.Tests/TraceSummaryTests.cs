// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The screen fixtures' Chromium trace summary (<see cref="TraceSummary"/>): a long thread task is named with the code
/// that posted it, so the log of a run whose page frames stalled says what the stalled thread ran (#250); and a press's
/// frame is followed from its pointerdown to the paint handed to the host, so a flash that reaches the recording late says
/// which step held it (#195); and a GPU-process stall of #250 is named by a line of its own, which is the screen test's
/// Unstable signature for that cause.
/// </summary>
public sealed class TraceSummaryTests
{
    [Fact]
    public void TheLongestThreadTasksAreNamedWithTheCodeThatPostedThem()
    {
        JsonNode trace = JsonNode.Parse("""
            {
              "method": "Tracing.dataCollected",
              "params": {
                "value": [
                  { "ph": "M", "name": "thread_name", "pid": 1, "tid": 2, "args": { "name": "CrGpuMain" } },
                  { "ph": "X", "name": "ThreadControllerImpl::RunTask", "pid": 1, "tid": 2, "ts": 1000, "dur": 387000, "args": { "src_file": "gpu/ipc/service/gpu_channel.cc", "src_func": "ExecuteDeferredRequest" } },
                  { "ph": "X", "name": "Animation", "pid": 1, "tid": 2, "ts": 0, "dur": 500000 }
                ]
              }
            }
            """)!;

        string[] lines = [.. TraceSummary.Lines([trace], 25)];

        lines.Should().Contain("trace longest task: at 1 ms CrGpuMain ThreadControllerImpl::RunTask posted from gpu/ipc/service/gpu_channel.cc ExecuteDeferredRequest: 387 ms");
        lines.Where(line => line.StartsWith("trace longest task:", StringComparison.Ordinal)).Should().ContainSingle("a slice with no posting code is not a thread task");
    }

    [Fact]
    public void APressIsFollowedFromItsPointerdownToThePaintHandedToTheHost()
    {
        string[] path = [TraceSummary.PressPath([PressTrace(withPress: true)])];

        path.Should().Equal("press path from its pointerdown: pointerdown handled in 1 ms, main frame +10 ms for 2 ms, activate +13 ms for 1 ms, display draw +15 ms for 1 ms, capture +15 ms for 125 ms, paint to host +141 ms for 1 ms");
    }

    [Fact]
    public void APressFrameIsCountedFromThePointerdown()
    {
        string[] frames = [.. TraceSummary.PressFrames([PressTrace(withPress: true)])];

        frames.Should().ContainSingle("only the begin frame after the press is in its window").Which.Should()
            .StartWith("press frame at 8 ms: main frame +2, activate +5, display draw +7, capture +7")
            .And.EndWith("; next +482", "the frame ends at the next begin frame, though that one is past the window");
    }

    [Fact]
    public void ATraceWithNoPointerdownSaysSo()
    {
        TraceSummary.PressPath([PressTrace(withPress: false)]).Should().StartWith("press path: the trace has no pointerdown");
        TraceSummary.PressFrames([PressTrace(withPress: false)]).Should().BeEmpty();
    }

    [Fact]
    public void AGpuProcessMainThreadTaskOverlappingADawnWorkerTaskIsAStall()
    {
        string[] lines = [.. TraceSummary.GpuProcessStalls([StallTrace(taskMilliseconds: 387, dawnStartMilliseconds: 100)], "the slides")];

        lines.Should().Equal("GPU-process stall: CrGpuMain task 387 ms alongside a Dawn worker task during the slides (at 1 ms, posted from gpu/ipc/service/gpu_channel.cc ExecuteDeferredRequest)");
        lines[0].Should().StartWith(TraceSummary.GpuProcessStall, "the line's fixed start is the screen test's Unstable signature");
    }

    [Theory]
    [InlineData(200)]
    [InlineData(450)]
    public void TheStallsBoundsAreStalls(int taskMilliseconds) =>
        TraceSummary.GpuProcessStalls([StallTrace(taskMilliseconds, dawnStartMilliseconds: 100)], "the slides").Should().ContainSingle();

    [Theory]
    [InlineData(199)]
    [InlineData(451)]
    public void ATaskOutsideTheStallsRangeIsNotAStall(int taskMilliseconds) =>
        TraceSummary.GpuProcessStalls([StallTrace(taskMilliseconds, dawnStartMilliseconds: 100)], "the slides").Should().BeEmpty();

    [Fact]
    public void ATaskWithNoDawnWorkerTaskOverlappingItIsNotAStall() =>
        TraceSummary.GpuProcessStalls([StallTrace(taskMilliseconds: 387, dawnStartMilliseconds: 500)], "the slides").Should().BeEmpty();

    [Fact]
    public void ATraceWithoutAStallHasNoStallLine()
    {
        JsonNode quiet = JsonNode.Parse("""
            { "method": "Tracing.dataCollected", "params": { "value": [
              { "ph": "M", "name": "thread_name", "pid": 1, "tid": 2, "args": { "name": "CrGpuMain" } },
              { "ph": "X", "name": "ThreadControllerImpl::RunTask", "pid": 1, "tid": 2, "ts": 1000, "dur": 4000, "args": { "src_file": "a.cc", "src_func": "F" } }
            ] } }
            """)!;

        TraceSummary.GpuProcessStalls([quiet], "the slides").Should().BeEmpty();
        TraceSummary.GpuProcessStalls([], "the slides").Should().BeEmpty();
    }

    /// <summary>
    /// A trace of the slides: a CrGpuMain task posted from the GPU channel at 1 ms, and a 20 ms Dawn worker task in the GPU
    /// process's thread pool, each starting when given (the times are the trace's, in milliseconds).
    /// </summary>
    private static JsonNode StallTrace(int taskMilliseconds, int dawnStartMilliseconds) => JsonNode.Parse($$"""
        {
          "method": "Tracing.dataCollected",
          "params": {
            "value": [
              { "ph": "M", "name": "thread_name", "pid": 1, "tid": 2, "args": { "name": "CrGpuMain" } },
              { "ph": "M", "name": "thread_name", "pid": 1, "tid": 3, "args": { "name": "ThreadPoolForegroundWorker" } },
              { "ph": "X", "name": "Frame", "pid": 1, "tid": 3, "ts": 0, "dur": 1 },
              { "ph": "X", "name": "ThreadControllerImpl::RunTask", "pid": 1, "tid": 2, "ts": 1000, "dur": {{taskMilliseconds * 1000}}, "args": { "src_file": "gpu/ipc/service/gpu_channel.cc", "src_func": "ExecuteDeferredRequest" } },
              { "ph": "X", "name": "DawnPlatformImpl::RunWorkerTask", "pid": 1, "tid": 3, "ts": {{dawnStartMilliseconds * 1000}}, "dur": 20000 }
            ]
          }
        }
        """)!;

    /// <summary>
    /// A press's trace: a pointerdown at 10 ms, then its frame's steps, each after a step of an earlier frame the path must
    /// pass over (a main frame and a paint from before the capture finished), and a begin frame before and after the press.
    /// </summary>
    private static JsonNode PressTrace(bool withPress)
    {
        string press = withPress
            ? """{ "ph": "X", "name": "EventDispatch", "pid": 1, "tid": 1, "ts": 10000, "dur": 1000, "args": { "data": { "type": "pointerdown" } } },"""
            : string.Empty;
        return JsonNode.Parse($$"""
            {
              "method": "Tracing.dataCollected",
              "params": {
                "value": [
                  { "ph": "M", "name": "thread_name", "pid": 1, "tid": 1, "args": { "name": "CrRendererMain" } },
                  { "ph": "M", "name": "thread_name", "pid": 1, "tid": 2, "args": { "name": "Compositor" } },
                  { "ph": "M", "name": "thread_name", "pid": 2, "tid": 3, "args": { "name": "VizCompositorThread" } },
                  { "ph": "M", "name": "thread_name", "pid": 3, "tid": 4, "args": { "name": "CrBrowserMain" } },
                  {{press}}
                  { "ph": "X", "name": "ExternalBeginFrameSource::OnBeginFrame", "pid": 2, "tid": 3, "ts": 4000, "dur": 100 },
                  { "ph": "X", "name": "ProxyMain::BeginMainFrame", "pid": 1, "tid": 1, "ts": 5000, "dur": 2000 },
                  { "ph": "X", "name": "ExternalBeginFrameSource::OnBeginFrame", "pid": 2, "tid": 3, "ts": 18000, "dur": 100 },
                  { "ph": "X", "name": "ProxyMain::BeginMainFrame", "pid": 1, "tid": 1, "ts": 20000, "dur": 2000 },
                  { "ph": "X", "name": "LayerTreeHostImpl::ActivateSyncTree", "pid": 1, "tid": 2, "ts": 23000, "dur": 1000 },
                  { "ph": "X", "name": "Display::DrawAndSwap", "pid": 2, "tid": 3, "ts": 25000, "dur": 1000 },
                  { "ph": "b", "cat": "gpu.capture", "id": "0x1", "name": "Capture", "pid": 2, "tid": 3, "ts": 25200 },
                  { "ph": "X", "name": "CefRenderWidgetHostViewOSR::OnAcceleratedPaint", "pid": 3, "tid": 4, "ts": 40000, "dur": 1000 },
                  { "ph": "e", "cat": "gpu.capture", "id": "0x1", "name": "Capture", "pid": 2, "tid": 3, "ts": 150200 },
                  { "ph": "X", "name": "CefRenderWidgetHostViewOSR::OnAcceleratedPaint", "pid": 3, "tid": 4, "ts": 151000, "dur": 1000 },
                  { "ph": "X", "name": "ExternalBeginFrameSource::OnBeginFrame", "pid": 2, "tid": 3, "ts": 500000, "dur": 100 }
                ]
              }
            }
            """)!;
    }
}
