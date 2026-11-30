// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The compositor texture's own logic against a GPU with no hardware: allocation checks, the consumer lease reference
/// count, and its guards (a retained texture is neither rendered again nor deleted). Not hardware tests.
/// </summary>
public sealed class LinuxOwnedTextureTests : IDisposable
{
    private readonly FakeEglGraphics _egl = new();
    private readonly LinuxGpuContext _graphics;

    public LinuxOwnedTextureTests()
    {
        _graphics = _egl.Open();
        _egl.Calls.Clear();
    }

    public void Dispose()
    {
        _graphics.Dispose();
        _egl.Dispose();
    }

    [Fact]
    public void ATextureIsAllocatedCheckedAndWrappedAtItsSize()
    {
        using var texture = LinuxOwnedTexture.Create(_graphics, 32, 16);

        _egl.Calls.Should().Equal("CreateTexture", "GlError", "ResetSkia", "WrapOwnedTexture");
        texture.Texture.Should().Be(7);
        texture.Width.Should().Be(32);
        texture.Height.Should().Be(16);
        texture.Surface.Canvas.DeviceClipBounds.Size.Should().Be(new SKSizeI(32, 16));
    }

    [Fact]
    public void AGlesAllocationErrorFailsAndDeletesTheTextureAfterCompletingGpuWork()
    {
        _egl.QueueGlErrors(0x0505);

        Action create = () => LinuxOwnedTexture.Create(_graphics, 32, 16);

        create.Should().Throw<InvalidOperationException>().WithMessage("GLES could not allocate the owned composition texture.");
        _egl.Calls.Should().ContainInOrder("FlushSkiaAndWait", "Finish", "DeleteOwnedTexture", "ResetSkia");
        _egl.Textures.Single().Deleted.Should().BeTrue();
    }

    [Fact]
    public void ATextureGlesNeverGeneratedFailsWithoutGpuWork()
    {
        _egl.NextTexture = 0;

        Action create = () => LinuxOwnedTexture.Create(_graphics, 32, 16);

        create.Should().Throw<InvalidOperationException>().WithMessage("GLES could not allocate the owned composition texture.");
        _egl.Calls.Should().NotContain("FlushSkiaAndWait");
    }

    [Fact]
    public void ATextureSkiaCannotWrapFails()
    {
        _egl.Failing.Add("WrapOwnedTexture");

        Action create = () => LinuxOwnedTexture.Create(_graphics, 32, 16);

        create.Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the owned composition texture.");
        _egl.Textures.Single().Deleted.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 16)]
    [InlineData(32, -1)]
    public void ATextureNeedsAPositiveSize(int width, int height)
    {
        Action create = () => LinuxOwnedTexture.Create(_graphics, width, height);

        create.Should().Throw<ArgumentOutOfRangeException>();
        _egl.Calls.Should().BeEmpty();
    }

    [Fact]
    public void RetainingCompletesProducerWorkAndARetainedTextureIsNeitherRenderedNorDeleted()
    {
        var texture = LinuxOwnedTexture.Create(_graphics, 32, 16);
        _egl.Calls.Clear();

        IDisposable lease = texture.Retain();

        _egl.Calls.Should().Equal("MakeCurrent", "FlushSkiaAndWait", "Finish", "GlError");
        texture.IsRetained.Should().BeTrue();
        Action render = () => _ = texture.Surface;
        render.Should().Throw<InvalidOperationException>().WithMessage("A retained compositor texture cannot be rendered again.");
        Action delete = texture.Dispose;
        delete.Should().Throw<InvalidOperationException>().WithMessage("GPU consumers must release the compositor texture before disposal.");
        _egl.Textures.Single().Deleted.Should().BeFalse();

        lease.Dispose();
        texture.IsRetained.Should().BeFalse();
        _ = texture.Surface;
        texture.Dispose();
        _egl.Textures.Single().Deleted.Should().BeTrue();
        texture.Texture.Should().Be(0);
    }

    [Fact]
    public void EachLeaseCountsOnceHoweverOftenItIsReleased()
    {
        using var texture = LinuxOwnedTexture.Create(_graphics, 32, 16);
        IDisposable first = texture.Retain();
        IDisposable second = texture.Retain();

        first.Dispose();
        first.Dispose();

        texture.IsRetained.Should().BeTrue("the second lease still holds the texture");
        second.Dispose();
        texture.IsRetained.Should().BeFalse();
    }

    [Fact]
    public void AGlesErrorBeforeRetainingFailsWithoutALease()
    {
        using var texture = LinuxOwnedTexture.Create(_graphics, 32, 16);
        _egl.QueueGlErrors(0x0502);

        Action retain = () => texture.Retain();

        retain.Should().Throw<InvalidOperationException>().WithMessage("GLES could not complete the composition texture before recording.");
        texture.IsRetained.Should().BeFalse();
    }

    [Fact]
    public void ADisposedTextureCannotBeRetainedOrRendered()
    {
        var texture = LinuxOwnedTexture.Create(_graphics, 32, 16);
        texture.Dispose();
        texture.Dispose();

        Action retain = () => texture.Retain();
        Action render = () => _ = texture.Surface;

        retain.Should().Throw<ObjectDisposedException>();
        render.Should().Throw<ObjectDisposedException>();
        _egl.Calls.Count(call => string.Equals(call, "DeleteOwnedTexture", StringComparison.Ordinal)).Should().Be(1);
    }
}
