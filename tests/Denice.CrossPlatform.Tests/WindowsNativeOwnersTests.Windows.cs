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
            _ = ComNative.Release(enumerator);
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
}
