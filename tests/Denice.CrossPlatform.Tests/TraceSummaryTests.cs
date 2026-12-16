// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The screen fixtures' Chromium trace summary (<see cref="TraceSummary"/>): a long thread task is named with the code
/// that posted it, so the log of a run whose page frames stalled says what the stalled thread ran (#250).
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
}
