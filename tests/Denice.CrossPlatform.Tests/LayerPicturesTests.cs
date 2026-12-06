// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;
using Owner = Denice.Desktop.Frames.LayerPictures.Owner;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The three pictures of a browser layer (frame-ownership design §4) on every OS: each move between owners, the latest
/// finished picture wins, a replaced ready picture goes back unseen, the frames thread never gets a picture being written,
/// and the main thread finds none free only while the GPU is two frames behind, and then waits for the oldest.
/// </summary>
public sealed class LayerPicturesTests
{
    private static readonly SKRect Visible = SKRect.Create(10, 20);

    [Fact]
    public void APictureMovesFromFreeToWrittenToReadyToOnScreenToRetiringAndBackToFree()
    {
        var pictures = new LayerPictures();
        pictures.HasPicture.Should().BeFalse();

        pictures.TryTakeFree(completedFrames: 0, out int first).Should().BeTrue();
        pictures.OwnerOf(first).Should().Be(Owner.Writing);
        pictures.HasPicture.Should().BeFalse("a picture being written is not finished");
        pictures.Publish(first, Visible);
        pictures.OwnerOf(first).Should().Be(Owner.Ready);
        pictures.HasPicture.Should().BeTrue();

        pictures.PickUp(lastDrawnFrame: -1);
        pictures.OwnerOf(first).Should().Be(Owner.OnScreen);
        pictures.OnScreen.Should().Be(new PictureSource(first, Visible));

        pictures.TryTakeFree(completedFrames: 0, out int second).Should().BeTrue();
        pictures.Publish(second, SKRect.Create(30, 40));
        pictures.PickUp(lastDrawnFrame: 4);
        pictures.OwnerOf(first).Should().Be(Owner.Retiring, "frame 4 drew it and may still be reading it");
        pictures.OnScreen.Should().Be(new PictureSource(second, SKRect.Create(30, 40)));

        pictures.TryTakeFree(completedFrames: 4, out int third).Should().BeTrue();
        third.Should().NotBe(first, "frame 4 has not finished");
        pictures.OwnerOf(first).Should().Be(Owner.Retiring);
        pictures.Abandon(third);
        pictures.TryTakeFree(completedFrames: 5, out _).Should().BeTrue();
        pictures.OwnerOf(first).Should().NotBe(Owner.Retiring, "frame 4 finished, so the picture came free");
    }

    [Fact]
    public void TheLatestFinishedPictureWinsAndTheOneItReplacesGoesBackUnseen()
    {
        var pictures = new LayerPictures();
        pictures.TryTakeFree(0, out int older).Should().BeTrue();
        pictures.Publish(older, Visible);
        pictures.TryTakeFree(0, out int newer).Should().BeTrue();
        pictures.Publish(newer, SKRect.Create(50, 60));

        pictures.OwnerOf(older).Should().Be(Owner.Free, "a replaced ready picture was never shown or read");
        pictures.PickUp(lastDrawnFrame: 0);
        pictures.OnScreen.Should().Be(new PictureSource(newer, SKRect.Create(50, 60)));
        pictures.OwnerOf(older).Should().Be(Owner.Free);
    }

    [Fact]
    public void TheFramesThreadNeverGetsAPictureBeingWritten()
    {
        var pictures = new LayerPictures();
        pictures.TryTakeFree(0, out int writing).Should().BeTrue();

        pictures.PickUp(lastDrawnFrame: 0);

        pictures.OnScreen.Should().BeNull("nothing is finished yet");
        pictures.OwnerOf(writing).Should().Be(Owner.Writing);
    }

    [Fact]
    public void NoPictureIsFreeOnlyWhileTheGpuIsTwoFramesBehindAndTheOldestRetiringIsAwaited()
    {
        var pictures = new LayerPictures();
        PublishAndPickUp(pictures, lastDrawnFrame: 0);
        PublishAndPickUp(pictures, lastDrawnFrame: 7);
        PublishAndPickUp(pictures, lastDrawnFrame: 8);

        // Pictures retire after frames 7 and 8; the GPU has finished only up to frame 6.
        pictures.TryTakeFree(completedFrames: 7, out _).Should().BeFalse("one picture is on screen and two are retiring");
        pictures.OldestRetiringFrame().Should().Be(7);

        pictures.TryTakeFree(completedFrames: 8, out int freed).Should().BeTrue("frame 7 finished");
        pictures.OwnerOf(freed).Should().Be(Owner.Writing);
        pictures.OldestRetiringFrame().Should().Be(8);
    }

    [Fact]
    public void AWrittenPictureCanBeAbandonedButNoOtherMoveSkipsAnOwner()
    {
        var pictures = new LayerPictures();
        pictures.TryTakeFree(0, out int picture).Should().BeTrue();
        pictures.Abandon(picture);
        pictures.OwnerOf(picture).Should().Be(Owner.Free);

        FluentActions.Invoking(() => pictures.Publish(picture, Visible)).Should().Throw<InvalidOperationException>("only a picture being written is published");
        FluentActions.Invoking(() => pictures.Abandon(picture)).Should().Throw<InvalidOperationException>("only a picture being written is abandoned");
    }

    private static void PublishAndPickUp(LayerPictures pictures, long lastDrawnFrame)
    {
        pictures.TryTakeFree(0, out int picture).Should().BeTrue();
        pictures.Publish(picture, Visible);
        pictures.PickUp(lastDrawnFrame);
    }
}
