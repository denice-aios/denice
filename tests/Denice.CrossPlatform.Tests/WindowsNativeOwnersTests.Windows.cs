// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The COM runtime owner (<see cref="IComRuntime"/>, the one owner of ole32) and the loaded-module owner
/// (<see cref="IImagePatcher"/>, kernel32's GetModuleHandleW) against the real operating system, on every Windows test
/// leg: creating the device enumerator needs no audio device.
/// </summary>
public sealed class WindowsNativeOwnersTests
{
    private static readonly IComRuntime Com = ComRuntime.Shared;
    private static readonly IImagePatcher Modules = WindowsImagePatcher.Shared;

    [Fact]
    public void TheComRuntimeCreatesTheDeviceEnumeratorInTheMultithreadedApartment()
    {
        int apartment = Com.InitializeMultithreaded();
        Assert.True(apartment >= 0, $"CoInitializeEx returned 0x{apartment:x8}.");
        try
        {
            int status = Com.CreateInstance(WindowsAudioRedirection.DeviceEnumerator, 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint enumerator);

            Assert.Equal(ComNative.Ok, status);
            Assert.NotEqual(0, enumerator);
            _ = Com.Release(enumerator);
        }
        finally
        {
            Com.Uninitialize();
        }
    }

    [Fact]
    public void AFailedCreationHandsBackNoObject()
    {
        int apartment = Com.InitializeMultithreaded();
        Assert.True(apartment >= 0, $"CoInitializeEx returned 0x{apartment:x8}.");
        try
        {
            int status = Com.CreateInstance(new Guid("0D3E2B2C-6B7E-4F55-9D1B-6A1D2B4C9E01"), 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint instance);

            Assert.True(status < 0, $"CoCreateInstance of an unregistered class returned 0x{status:x8}.");
            Assert.Equal(0, instance);
        }
        finally
        {
            Com.Uninitialize();
        }
    }

    [Fact]
    public void TheModuleOwnerFindsLoadedModulesOnly()
    {
        Assert.NotEqual(0, Modules.FindModule(null));
        Assert.NotEqual(0, Modules.FindModule("kernel32.dll"));
        Assert.Equal(0, Modules.FindModule("denice-no-such-module.dll"));
        Assert.Throws<ArgumentException>(() => Modules.FindModule(string.Empty));
    }

    [Fact]
    public void BorrowedComMemoryIsReadAndWrittenThroughTheOwner()
    {
        nint memory = Com.CopyToTaskMemory([1, 2, 3, 4, 5, 6, 7, 8]);
        try
        {
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Com.Borrow<byte>(memory, 8).ToArray());
            Assert.True(Com.Store(memory, 0x0102030405060708L));
            Assert.Equal(0x0102030405060708L, Com.Borrow<long>(memory, 1)[0]);
            Assert.False(Com.Store(0, 1L));
            Assert.True(Com.Borrow<byte>(0, 0).IsEmpty);
            Assert.Throws<ArgumentOutOfRangeException>(() => Com.Borrow<byte>(0, 1).Length);
            Assert.Throws<ArgumentOutOfRangeException>(() => Com.Borrow<byte>(memory, -1).Length);
        }
        finally
        {
            Com.FreeTaskMemory(memory);
        }

        nint text = ComNative.TaskString("{endpoint}");
        Assert.Equal("{endpoint}", Com.ReadString(text));
        Com.FreeTaskMemory(text);
        Assert.Equal(string.Empty, Com.ReadString(0));
        Com.FreeTaskMemory(0);
    }

    [Fact]
    public void ADeniceObjectIsExposedQueriedWrappedAndReleased()
    {
        var endpoint = new FakeEndpoint("{render}", 0);
        nint device = Com.Expose(endpoint, typeof(IMMDevice).GUID);
        Assert.NotEqual(0, device);
        nint flowing = Com.QueryInterface(device, typeof(IMMEndpoint).GUID);
        Assert.NotEqual(0, flowing);
        Assert.Equal(0, Com.Wrap<IMMEndpoint>(flowing).GetDataFlow(out int flow));
        Assert.Equal(0, flow);
        Assert.Equal(0, Com.QueryInterface(device, typeof(IAudioClient).GUID));
        _ = Com.Release(flowing);
        _ = Com.Release(device);
        Assert.Equal(0u, Com.Release(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Com.Wrap<IMMDevice>(0));
    }

    [Fact]
    public void TheModulePatcherReadsImagesAndResolvesExports()
    {
        nint kernel32 = Modules.FindModule("kernel32.dll");
        ReadOnlySpan<byte> image = Modules.MappedImage(kernel32);
        Assert.Equal((byte)'M', image[0]);
        Assert.Equal((byte)'Z', image[1]);
        Assert.NotEqual(0, Modules.ResolveExport(kernel32, "GetProcAddress"));
        Assert.Equal(0, Modules.ResolveExport(kernel32, "DeniceNoSuchExport"));
        Assert.NotEqual(0, Modules.LoadAudioEndpointModule());
        Assert.Throws<ArgumentOutOfRangeException>(() => Modules.ResolveOrdinal(kernel32, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Modules.MappedImage(0).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => Modules.TryReplaceSlot(0, 0, out _));
    }
}
