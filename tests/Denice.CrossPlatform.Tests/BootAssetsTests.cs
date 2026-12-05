// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using Denice.Desktop.Audio;
using Denice.Desktop.Boot;
using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The boot show's data files embedded in the app, one file each, on every OS: the AAIE mark (6,000 points, as the design
/// file brand/aaie-logo-02-points.js at e7b538b has), the Inviting sound and its reduced-motion form (each loud and quiet
/// where the startup page's sound is), and the layout numbers the host places the orb with before any page reports.
/// </summary>
public sealed class BootAssetsTests
{
    private const int Rate = MixerCore.SampleRate;

    [Fact]
    public void TheMarkHasTheDesignFilesPointsEachInsideTheMarkAndLitInOneOfItsThreeColours()
    {
        OrbMark mark = OrbMark.Aaie;

        mark.Count.Should().Be(6000, "the design's traced mark has 6,000 points");
        var lights = new HashSet<SKColor>();
        for (int index = 0; index < mark.Count; index++)
        {
            OrbMark.MarkPoint point = mark[index];
            point.X.Should().BeInRange(-1.01f, 1.01f);
            point.Y.Should().BeInRange(-1.01f, 1.01f);
            lights.Add(point.Light);
        }

        lights.Should().BeEquivalentTo([new SKColor(96, 128, 255), new SKColor(40, 224, 204), new SKColor(236, 246, 255)], "navy, teal and white, in the orb's light");
    }

    [Fact]
    public void TheMarkIsShuffledTheSameWayEveryTime()
    {
        OrbMark first = OrbMark.Load();
        OrbMark second = OrbMark.Load();

        Enumerable.Range(0, first.Count).Select(index => first[index]).Should().Equal(Enumerable.Range(0, second.Count).Select(index => second[index]));
        using JsonDocument file = BootAssets.ReadJson(BootAssets.Mark);
        float[] fileOrder = file.RootElement.GetProperty("points").EnumerateArray().Select(point => (float)((point[1].GetDouble() - 500) / 499)).ToArray();
        Enumerable.Range(0, first.Count).Select(index => first[index].X).Should().NotEqual(fileOrder, "the points are shuffled so every part of the mark draws from every part of the core");
        Enumerable.Range(0, first.Count).Select(index => first[index].X).Should().BeEquivalentTo(fileOrder, "the shuffle keeps every point");
    }

    [Theory]
    [InlineData("{\"centre\": 500, \"half\": 499, \"light\": {\"n\": [1, 2, 3]}, \"points\": [[\"x\", 1, 2]]}")]
    [InlineData("{\"centre\": 500, \"half\": 499, \"light\": {\"n\": [1, 2]}, \"points\": [[\"n\", 1, 2]]}")]
    [InlineData("{\"centre\": 500, \"half\": 499, \"light\": {\"n\": [1, 2, 3]}, \"points\": [[\"n\", 1]]}")]
    [InlineData("{\"centre\": 500, \"half\": 0, \"light\": {\"n\": [1, 2, 3]}, \"points\": []}")]
    [InlineData("{\"centre\": 500, \"half\": 499, \"points\": []}")]
    [InlineData("{\"half\": 499, \"light\": {}, \"points\": []}")]
    public void AMalformedMarkIsRefused(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        Action read = () => OrbMark.Read(document.RootElement);

        read.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void TheInvitingSoundIsLoudAtTheJitterAndSwellsThroughTheOpening()
    {
        HostSound sound = HostSound.Inviting;

        sound.LeadSeconds.Should().BeApproximately(0.08, 1e-6, "the surge starts 0.08 s before the jitter");
        int jitter = sound.CueFrame;
        int open = jitter + (int)((BootShow.OpenFrom - BootShow.JitterFrom) * Rate);
        int idle = jitter + (int)((BootShow.IdleFrom - BootShow.JitterFrom) * Rate);
        LoudestWindow(sound, 0, sound.Frames).Should().BeInRange(jitter - (int)(0.08 * Rate), jitter + (int)(0.15 * Rate), "the jitter's thump is the loudest moment");
        LoudestWindow(sound, open, sound.Frames).Should().BeInRange(open, idle, "the swell rises and falls under the opening");
        Peak(sound, jitter + (int)(0.2 * Rate), jitter + (int)(0.3 * Rate)).Should().BeLessThan(Peak(sound, open + (int)(0.6 * Rate), open + (int)(0.9 * Rate)), "the page is quiet between the jitter and the swell");
        Peak(sound, sound.Frames - (int)(0.05 * Rate), sound.Frames).Should().BeLessThan(0.001f, "the room's tail has died away");
    }

    [Fact]
    public void TheReducedSoundIsSilentThroughTheJitterAndSwellsAsTheIdleOrbFadesIn()
    {
        HostSound sound = HostSound.InvitingReduced;

        sound.LeadSeconds.Should().BeApproximately(0.08, 1e-6, "both forms line up on the jitter's moment");
        int jitter = sound.CueFrame;
        Peak(sound, 0, jitter + (int)(0.14 * Rate)).Should().Be(0, "reduced motion has no surge, sparkle or thump; its swell starts as the mark fades out");
        LoudestWindow(sound, 0, sound.Frames).Should().BeInRange(jitter + (int)(0.15 * Rate), jitter + (int)(0.75 * Rate), "the swell is 0.6 s long");
    }

    [Fact]
    public void TheLayoutNumbersAreTheScreensAndPlaceTheNoneOrbWhereTheStartupPageReportsIt()
    {
        LayoutNumbers numbers = LayoutNumbers.Screen;

        numbers.Should().Be(new LayoutNumbers(16, 0.36));
        numbers.NoneOrbSlot(new SKSizeI(1024, 768)).Should().Be(SKRect.Create(374, 246, 276, 276), "layout.js orbIn: floor4(min(992, 736, 0.36 x 768)), centred inside the margin");
        numbers.NoneOrbSlot(new SKSizeI(1280, 800)).Should().Be(SKRect.Create(496, 256, 288, 288));
        numbers.NoneOrbSlot(new SKSizeI(300, 2000)).Should().Be(SKRect.Create(16, 866, 268, 268), "a narrow window fits the orb to its width");
        numbers.NoneOrbSlot(new SKSizeI(32, 32)).Should().BeNull("no orb fits inside the margins");
        numbers.NoneOrbSlot(SKSizeI.Empty).Should().BeNull();
    }

    [Fact]
    public void AMissingBootFileOrNumberIsRefused()
    {
        Action missing = () => BootAssets.Read("missing.json");
        using JsonDocument document = JsonDocument.Parse("{\"margin\": \"16\"}");
        Action notANumber = () => BootAssets.Number(document.RootElement, "margin");
        Action absent = () => BootAssets.Number(document.RootElement, "orbHeight");

        missing.Should().Throw<InvalidOperationException>().WithMessage("*Denice.Desktop.Boot.missing.json*");
        notANumber.Should().Throw<InvalidDataException>().WithMessage("*'margin'*");
        absent.Should().Throw<InvalidDataException>().WithMessage("*'orbHeight'*");
    }

    private static float Peak(HostSound sound, int from, int to)
    {
        float peak = 0;
        for (int frame = Math.Max(0, from); frame < Math.Min(to, sound.Frames); frame++)
        {
            peak = Math.Max(peak, Math.Max(Math.Abs(sound.Left[frame]), Math.Abs(sound.Right[frame])));
        }

        return peak;
    }

    /// <summary>Gets the start of the loudest 50 ms window (by energy) between two frames.</summary>
    private static int LoudestWindow(HostSound sound, int from, int to)
    {
        const int window = Rate / 20;
        int loudest = from;
        double most = -1;
        for (int start = from; start + window <= to; start += window / 2)
        {
            double energy = 0;
            for (int frame = start; frame < start + window; frame++)
            {
                energy += (sound.Left[frame] * sound.Left[frame]) + (sound.Right[frame] * sound.Right[frame]);
            }

            if (energy > most)
            {
                most = energy;
                loudest = start;
            }
        }

        return loudest;
    }
}
