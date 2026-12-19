// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// How the parent reads a fixture child's standard output (<see cref="FixtureChildProcess.ReadTextAsync(Stream, TaskCompletionSource?)"/>):
/// it keeps every byte, and it sees the child's failure report, from which the child's shutdown is bounded, also when the
/// report arrives split across reads.
/// </summary>
public sealed class FixtureChildProcessTests
{
    [Fact]
    public async Task AFailureReportSplitAcrossReadsIsSeenAndTheTextIsKept()
    {
        string report = "Fixture stage at 0.01 s: screen run\r\n" + FixtureChildProcess.FailurePrefix + "The bundled startup page could not be shown\r\n";
        var failure = new TaskCompletionSource();
        using var pipe = new ChunkedStream(Encoding.UTF8.GetBytes(report), chunk: 7);

        string text = await FixtureChildProcess.ReadTextAsync(pipe, failure);

        text.Should().Be(report);
        failure.Task.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task OutputWithoutAFailureReportLeavesTheFailureOpen()
    {
        var failure = new TaskCompletionSource();
        using var pipe = new ChunkedStream(Encoding.UTF8.GetBytes("Fixture stage at 0.01 s: screen run\nFixture child ok\n"), chunk: 5);

        _ = await FixtureChildProcess.ReadTextAsync(pipe, failure);

        failure.Task.IsCompleted.Should().BeFalse();
    }

    /// <summary>A pipe that hands over its bytes a few at a time, as a child's output arrives.</summary>
    private sealed class ChunkedStream(byte[] bytes, int chunk) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = Math.Min(Math.Min(count, chunk), bytes.Length - _position);
            Array.Copy(bytes, _position, buffer, offset, read);
            _position += read;
            return read;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
