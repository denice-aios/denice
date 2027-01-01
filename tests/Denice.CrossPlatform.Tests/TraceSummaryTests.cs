// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The screen fixtures' Chromium trace summary (<see cref="TraceSummary"/>): a long thread task is named with the code
/// that posted it, so the log of a run whose page frames stalled says what the stalled thread ran (#250); and a press's
/// frame is followed from its pointerdown to the paint handed to the host, so a flash that reaches the recording late says
/// which step held it (#195); and a column of the screen's slide that jumped is explained from the slide's trace: the
/// #250 GPU-process stall, the host's gap in frame requests, or no cause found.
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
    public void AJumpInsideAGpuProcessStallIsThatStall()
    {
        string cause = TraceSummary.JumpCause([MoveTrace(stallMilliseconds: 387)], 0, from: 150, to: 300);

        cause.Should().Be("Chromium's GPU process stalled 387 ms (CrGpuMain task alongside a Dawn worker task, posted from gpu/ipc/service/gpu_channel.cc ExecuteDeferredRequest)");
        cause.Should().StartWith(TraceSummary.GpuProcessStalled, "only this cause's failure carries the screen test's Unstable signature");
    }

    [Fact]
    public void AJumpOutsideTheStallIsNotTheStall() =>
        TraceSummary.JumpCause([MoveTrace(stallMilliseconds: 387)], 0, from: 600, to: 700).Should()
            .Be("no cause found in the trace (the longest wait between the host's frame requests through it was 16 ms)");

    [Fact]
    public void TheJumpIsTimedFromItsOwnMovesMark() =>
        TraceSummary.JumpCause([MoveTrace(stallMilliseconds: 387)], 1, from: 150, to: 300).Should().NotStartWith(TraceSummary.GpuProcessStalled, "the second move starts 2 s later");

    [Theory]
    [InlineData(200, true)]
    [InlineData(450, true)]
    [InlineData(199, false)]
    [InlineData(451, false)]
    public void OnlyATaskOf200To450MsIsTheStall(int stallMilliseconds, bool stall) =>
        TraceSummary.JumpCause([MoveTrace(stallMilliseconds)], 0, from: 150, to: 190).StartsWith(TraceSummary.GpuProcessStalled, StringComparison.Ordinal).Should().Be(stall);

    [Fact]
    public void AGpuProcessTaskWithNoDawnWorkerTaskBesideItIsNotTheStall() =>
        TraceSummary.JumpCause([MoveTrace(stallMilliseconds: 387, dawn: false)], 0, from: 150, to: 300).Should().NotStartWith(TraceSummary.GpuProcessStalled);

    [Fact]
    public void AJumpThroughAGapInTheHostsFrameRequestsIsTheHostsGap() =>
        TraceSummary.JumpCause([MoveTrace(stallMilliseconds: null, hostGapFrom: 140, hostGapMilliseconds: 240)], 0, from: 150, to: 300).Should()
            .Be("our host sent no frame requests for 256 ms", "the last request before the gap was at 128 ms and the next at 384 ms");

    [Fact]
    public void ATraceWithoutTheMovesMarkSaysSo() =>
        TraceSummary.JumpCause([], 0, from: 150, to: 300).Should().Be("no cause found: the trace has no mark of the move's start");

    [Fact]
    public void AColumnThatJumpedIsExplainedAndOneThatGlidedIsNot()
    {
        // Column 1 (the orb) jumps from 766 to 402 between 150 and 300 ms; column 2 (the display) glides.
        JsonNode state = new JsonObject { ["motion"] = JsonNode.Parse("[[0,766,900],[150,766,880],[300,402,860],[316,402,840],[332,402,820],[348,402,800],[364,402,780],[380,402,760]]") };

        IReadOnlyDictionary<int, string> jumps = ScreenSlice.ExplainJumps(state, [MoveTrace(stallMilliseconds: 387)], 0);

        jumps[1].Should().StartWith(TraceSummary.GpuProcessStalled);
        jumps.Should().NotContainKey(2, "the display glided");
        state.ToJsonString().Should().NotContain(TraceSummary.GpuProcessStalled, "the state is printed by the layout checks' failures, which must not carry a jump's cause");
    }

    [Fact]
    public void AStallWithoutAJumpExplainsNothing()
    {
        JsonNode state = new JsonObject { ["motion"] = JsonNode.Parse("[[0,766,900],[16,700,880],[32,640,860],[48,580,840],[64,520,820],[80,460,800],[96,402,780]]") };

        ScreenSlice.ExplainJumps(state, [MoveTrace(stallMilliseconds: 387)], 0).Should().BeEmpty();
    }

    /// <summary>
    /// A trace of two moves: each move's mark (at 1 s and 3 s, an instant event as the live trace has it), the host's frame requests every 16 ms from 1 s to 4 s (none
    /// for the gap given, from the first mark), and, when given, a CrGpuMain task posted from the GPU channel 100 ms after
    /// the first mark with a Dawn worker task beside it.
    /// </summary>
    private static JsonObject MoveTrace(int? stallMilliseconds, bool dawn = true, int hostGapFrom = 0, int hostGapMilliseconds = 0)
    {
        const int Mark = 1_000_000;
        var events = new JsonArray(
            JsonNode.Parse("""{ "ph": "M", "name": "thread_name", "pid": 1, "tid": 2, "args": { "name": "CrGpuMain" } }"""),
            JsonNode.Parse("""{ "ph": "M", "name": "thread_name", "pid": 1, "tid": 3, "args": { "name": "ThreadPoolForegroundWorker" } }"""),
            JsonNode.Parse("""{ "ph": "M", "name": "thread_name", "pid": 2, "tid": 4, "args": { "name": "VizCompositorThread" } }"""),
            JsonNode.Parse($$"""{ "ph": "I", "s": "t", "cat": "blink.user_timing", "name": "{{TraceSummary.MotionMark}}", "pid": 3, "tid": 5, "ts": {{Mark}} }"""),
            JsonNode.Parse($$"""{ "ph": "I", "s": "t", "cat": "blink.user_timing", "name": "{{TraceSummary.MotionMark}}", "pid": 3, "tid": 5, "ts": {{Mark + 2_000_000}} }"""));
        for (int at = Mark; at < Mark + 3_000_000; at += 16_000)
        {
            if (at < Mark + (hostGapFrom * 1000) || at >= Mark + ((hostGapFrom + hostGapMilliseconds) * 1000))
            {
                events.Add(JsonNode.Parse($$"""{ "ph": "X", "name": "ExternalBeginFrameSource::OnBeginFrame", "pid": 2, "tid": 4, "ts": {{at}}, "dur": 100 }"""));
            }
        }

        if (stallMilliseconds is { } stall)
        {
            events.Add(JsonNode.Parse($$"""{ "ph": "X", "name": "ThreadControllerImpl::RunTask", "pid": 1, "tid": 2, "ts": {{Mark + 100_000}}, "dur": {{stall * 1000}}, "args": { "src_file": "gpu/ipc/service/gpu_channel.cc", "src_func": "ExecuteDeferredRequest" } }"""));
            if (dawn)
            {
                events.Add(JsonNode.Parse($$"""{ "ph": "X", "name": "DawnPlatformImpl::RunWorkerTask", "pid": 1, "tid": 3, "ts": {{Mark + 150_000}}, "dur": 20000 }"""));
            }
        }

        return new JsonObject { ["method"] = "Tracing.dataCollected", ["params"] = new JsonObject { ["value"] = events } };
    }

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
