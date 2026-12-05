// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux GPU fixtures' recording decoder: ffmpeg, which the GPU fixture job's test-host step installs, as the macOS
/// validation's mp4-ramps.py decodes. A missing ffmpeg fails the check: the fixture job installs it, and the check is never
/// skipped.
/// </summary>
internal sealed class LinuxRecordingDecoder : IRecordingDecoder
{
    private const string Ffmpeg = "ffmpeg";
    private static readonly TimeSpan DecodeLimit = TimeSpan.FromSeconds(60);
    private readonly IFileReader _files;
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="LinuxRecordingDecoder"/> class.</summary>
    /// <param name="files">Reads the recording's tracks.</param>
    /// <param name="clock">The fixture's clock, which bounds each decode.</param>
    internal LinuxRecordingDecoder(IFileReader files, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        _files = files;
        _clock = clock;
    }

    /// <inheritdoc />
    public float[] DecodeLeftChannel(string recording) =>
        AudioProofScore.Channel(Decode(["-v", "error", "-i", recording, "-map", "0:a", "-f", "f32le", "-ar", RecordingAudioTimeline.SampleRate.ToString(CultureInfo.InvariantCulture), "-"], "audio"), 0);

    /// <inheritdoc />
    public LumaFrame DecodeFrame(string recording, double seconds)
    {
        Mp4Track video = Assert.Single(Mp4Track.Read(_files.ReadAllBytes(recording)), track => string.Equals(track.Handler, "vide", StringComparison.Ordinal));
        string at = seconds.ToString("F3", CultureInfo.InvariantCulture);
        byte[] luma = Decode(["-v", "error", "-ss", at, "-i", recording, "-map", "0:v", "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "gray", "-"], "video frame at " + at + " s");
        Assert.True(luma.Length == video.Width * video.Height, string.Create(CultureInfo.InvariantCulture, $"ffmpeg decoded {luma.Length} bytes for a {video.Width}x{video.Height} frame at {at} s."));
        return new LumaFrame(video.Width, video.Height, luma);
    }

    /// <summary>Runs ffmpeg over the recording and returns what it writes to its output.</summary>
    private byte[] Decode(string[] arguments, string what)
    {
        ITestProcess process;
        try
        {
            process = TestProcess.Start(new TestProcessStart(Ffmpeg, arguments, [], RedirectInput: false, RedirectOutput: true, RedirectError: true));
        }
        catch (System.ComponentModel.Win32Exception missing)
        {
            throw new InvalidOperationException("The recording's checks require ffmpeg on the test host (the GPU fixture job's test-host step installs it); it was not found: " + missing.Message, missing);
        }

        using (process)
        using (var output = new MemoryStream())
        {
            Task<string> errors = FixtureChildProcess.ReadTextAsync(process.StandardError);
            process.StandardOutput.CopyTo(output);
            int exitCode;
            try
            {
                exitCode = process.WaitForExitAsync(DecodeLimit, _clock).GetAwaiter().GetResult();
            }
            catch (TimeoutException timeout)
            {
                process.Kill(entireTree: false);
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"ffmpeg did not decode the recording's {what} within {DecodeLimit.TotalSeconds:F0} seconds."), timeout);
            }

            if (exitCode != 0)
            {
                throw new InvalidOperationException($"ffmpeg could not decode the recording's {what} (exit {exitCode}): {errors.GetAwaiter().GetResult()}");
            }

            return output.ToArray();
        }
    }
}
