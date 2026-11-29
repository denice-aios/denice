// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The shared audio track write planner, driven with no encoder on every OS.</summary>
public sealed class AudioWritePlannerTests
{
    private const int Block = AudioWritePlanner.SilenceBlockFrames;

    private readonly AudioWritePlanner _plan = AudioWritePlanner.Create(3);

    [Fact]
    public void AnEmptyTrack_HasNothingToWrite()
    {
        Assert.Equal(default, _plan.Next());
        Assert.True(_plan.IsSilenceComplete);
        Assert.Equal(0, _plan.WrittenPosition);
    }

    [Fact]
    public void SilenceTarget_OnlyGrows_AndIsWrittenInBlocks()
    {
        _plan.ExtendSilence(Block + 100);
        _plan.ExtendSilence(10);
        Assert.Equal(Block + 100, _plan.SilenceTarget);
        Assert.False(_plan.IsSilenceComplete);

        Assert.Equal(new AudioWrite(AudioWriteKind.Silence, 0, Block), WriteNext());
        Assert.Equal(new AudioWrite(AudioWriteKind.Silence, Block, 100), WriteNext());
        Assert.Equal(default, _plan.Next());
        Assert.True(_plan.IsSilenceComplete);
    }

    [Fact]
    public void SilenceBudget_LimitsBlocksPerDrain_AndANewDrainRestoresIt()
    {
        _plan.ExtendSilence(10 * Block);
        for (int block = 0; block < 3; block++)
        {
            Assert.Equal(AudioWriteKind.Silence, WriteNext().Kind);
        }

        Assert.Equal(default, _plan.Next());
        Assert.Equal(3 * Block, _plan.WrittenPosition);

        _plan.BeginDrain();
        Assert.Equal(new AudioWrite(AudioWriteKind.Silence, 3 * Block, Block), WriteNext());
    }

    [Fact]
    public void APacket_IsPrecededBySilenceUpToItsPosition()
    {
        Assert.Equal(new AudioWrite(AudioWriteKind.Silence, 0, Block), WritePacketStep(Block + 480, 480));
        Assert.Equal(new AudioWrite(AudioWriteKind.Silence, Block, 480), WritePacketStep(Block + 480, 480));
        Assert.Equal(new AudioWrite(AudioWriteKind.Packet, Block + 480, 480), WritePacketStep(Block + 480, 480));
        Assert.Equal(Block + 960, _plan.WrittenPosition);
    }

    [Fact]
    public void APacketAtTheWrittenPosition_IsWrittenDirectly()
    {
        Assert.Equal(new AudioWrite(AudioWriteKind.Packet, 0, 480), WritePacketStep(0, 480));
        Assert.Equal(new AudioWrite(AudioWriteKind.Packet, 480, 480), WritePacketStep(480, 480));
    }

    [Fact]
    public void APacketOverlappingWrittenSamples_IsRejected()
    {
        _ = WritePacketStep(0, 480);
        Assert.Throws<IOException>(() => _plan.Next(479, 480));
    }

    [Fact]
    public void APacketGap_WaitsWhenTheBudgetIsSpent_AndEachWrittenPacketRestoresIt()
    {
        long position = 4 * Block;
        for (int block = 0; block < 3; block++)
        {
            Assert.Equal(AudioWriteKind.Silence, WritePacketStep(position, 480).Kind);
        }

        Assert.Equal(default, _plan.Next(position, 480));

        _plan.BeginDrain();
        Assert.Equal(AudioWriteKind.Silence, WritePacketStep(position, 480).Kind);
        Assert.Equal(AudioWriteKind.Packet, WritePacketStep(position, 480).Kind);

        // The silence target after the last packet starts with a full budget in the same drain.
        _plan.ExtendSilence(position + 480 + (5 * Block));
        for (int block = 0; block < 3; block++)
        {
            Assert.Equal(AudioWriteKind.Silence, WriteNext().Kind);
        }

        Assert.Equal(default, _plan.Next());
    }

    [Fact]
    public void ASilenceTargetBehindWrittenPackets_IsAlreadyComplete()
    {
        _ = WritePacketStep(0, 480);
        _plan.ExtendSilence(100);
        Assert.True(_plan.IsSilenceComplete);
        Assert.Equal(default, _plan.Next());
    }

    [Fact]
    public void Written_RejectsNothing()
    {
        Assert.Throws<ArgumentException>(() => _plan.Written(default));
    }

    [Fact]
    public void Create_RequiresASilenceBudget()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioWritePlanner.Create(0));
    }

    private AudioWrite WriteNext()
    {
        AudioWrite next = _plan.Next();
        _plan.Written(next);
        return next;
    }

    private AudioWrite WritePacketStep(long position, int frames)
    {
        AudioWrite next = _plan.Next(position, frames);
        _plan.Written(next);
        return next;
    }
}
