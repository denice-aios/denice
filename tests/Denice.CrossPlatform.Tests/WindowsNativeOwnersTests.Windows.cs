// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The COM runtime owner (<see cref="IComRuntime"/>, the one owner of ole32) with its apartment task
/// (<see cref="IComApartment"/>), and the loaded-module owner
/// (<see cref="IImagePatcher"/>, kernel32's GetModuleHandleW) against the real operating system, on every Windows test
/// leg: creating the device enumerator needs no audio device.
/// </summary>
public sealed class WindowsNativeOwnersTests
{
    [Fact]
    public void TheComRuntimeCreatesTheDeviceEnumeratorInTheMultithreadedApartment()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        int apartment = ServiceLookup.Get<IComRuntime>().InitializeMultithreaded();
        Assert.True(apartment >= 0, $"CoInitializeEx returned 0x{apartment:x8}.");
        try
        {
            int status = ServiceLookup.Get<IComRuntime>().CreateInstance(WindowsAudioRedirection.DeviceEnumerator, 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint enumerator);

            Assert.Equal(ComNative.Ok, status);
            Assert.NotEqual(0, enumerator);
            _ = ServiceLookup.Get<IComRuntime>().Release(enumerator);
        }
        finally
        {
            ServiceLookup.Get<IComRuntime>().Uninitialize();
        }
    }

    [Fact]
    public void TheApartmentTaskJoinsTheMultithreadedApartmentAndLeavesItOnceOnTheJoiningThread()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.True(ServiceLookup.Get<IComApartment>().TryJoinMultithreaded(out IDisposable? membership, out ComFailure failure), failure.Describe());
        try
        {
            int status = ServiceLookup.Get<IComRuntime>().CreateInstance(WindowsAudioRedirection.DeviceEnumerator, 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint enumerator);
            Assert.Equal(ComNative.Ok, status);
            _ = ServiceLookup.Get<IComRuntime>().Release(enumerator);

            Exception? wrongThread = null;
            var other = new Thread(() => wrongThread = Record.Exception(membership.Dispose)) { IsBackground = true };
            other.Start();
            other.Join();
            Assert.Equal("A COM apartment must be left on the thread that joined it.", Assert.IsType<InvalidOperationException>(wrongThread).Message);
        }
        finally
        {
            membership.Dispose();
        }

        membership.Dispose();
    }

    [Fact]
    public void AComFailureNamesItsCallAndHresult() =>
        Assert.Equal("CoInitializeEx failed with 0x80010106.", new ComFailure("CoInitializeEx", unchecked((int)0x80010106)).Describe());

    [Fact]
    public void AFailedCreationHandsBackNoObject()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        int apartment = ServiceLookup.Get<IComRuntime>().InitializeMultithreaded();
        Assert.True(apartment >= 0, $"CoInitializeEx returned 0x{apartment:x8}.");
        try
        {
            int status = ServiceLookup.Get<IComRuntime>().CreateInstance(new Guid("0D3E2B2C-6B7E-4F55-9D1B-6A1D2B4C9E01"), 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint instance);

            Assert.True(status < 0, $"CoCreateInstance of an unregistered class returned 0x{status:x8}.");
            Assert.Equal(0, instance);
        }
        finally
        {
            ServiceLookup.Get<IComRuntime>().Uninitialize();
        }
    }

    [Fact]
    public void TheModuleOwnerFindsLoadedModulesOnly()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.NotEqual(0, ServiceLookup.Get<IImagePatcher>().FindModule(null));
        Assert.NotEqual(0, ServiceLookup.Get<IImagePatcher>().FindModule("kernel32.dll"));
        Assert.Equal(0, ServiceLookup.Get<IImagePatcher>().FindModule("denice-no-such-module.dll"));
        Assert.Throws<ArgumentException>(() => ServiceLookup.Get<IImagePatcher>().FindModule(string.Empty));
    }

    [Fact]
    public void BorrowedComMemoryIsReadAndWrittenThroughTheOwner()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        nint memory = ServiceLookup.Get<IComRuntime>().CopyToTaskMemory([1, 2, 3, 4, 5, 6, 7, 8]);
        try
        {
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, ServiceLookup.Get<IComRuntime>().Borrow<byte>(memory, 8).ToArray());
            Assert.True(ServiceLookup.Get<IComRuntime>().Store(memory, 0x0102030405060708L));
            Assert.Equal(0x0102030405060708L, ServiceLookup.Get<IComRuntime>().Borrow<long>(memory, 1)[0]);
            Assert.False(ServiceLookup.Get<IComRuntime>().Store(0, 1L));
            Assert.True(ServiceLookup.Get<IComRuntime>().Borrow<byte>(0, 0).IsEmpty);
            Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IComRuntime>().Borrow<byte>(0, 1).Length);
            Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IComRuntime>().Borrow<byte>(memory, -1).Length);
        }
        finally
        {
            ServiceLookup.Get<IComRuntime>().FreeTaskMemory(memory);
        }

        nint text = ComNative.TaskString("{endpoint}");
        Assert.Equal("{endpoint}", ServiceLookup.Get<IComRuntime>().ReadString(text));
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(text);
        Assert.Equal(string.Empty, ServiceLookup.Get<IComRuntime>().ReadString(0));
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(0);
    }

    [Fact]
    public void ADeniceObjectIsExposedQueriedWrappedAndReleased()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        var endpoint = new FakeEndpoint("{render}", 0);
        nint device = ServiceLookup.Get<IComRuntime>().Expose(endpoint, typeof(IMMDevice).GUID);
        Assert.NotEqual(0, device);
        nint flowing = ServiceLookup.Get<IComRuntime>().QueryInterface(device, typeof(IMMEndpoint).GUID);
        Assert.NotEqual(0, flowing);
        Assert.Equal(0, ServiceLookup.Get<IComRuntime>().Wrap<IMMEndpoint>(flowing).GetDataFlow(out int flow));
        Assert.Equal(0, flow);
        Assert.Equal(0, ServiceLookup.Get<IComRuntime>().QueryInterface(device, typeof(IAudioClient).GUID));
        _ = ServiceLookup.Get<IComRuntime>().Release(flowing);
        _ = ServiceLookup.Get<IComRuntime>().Release(device);
        Assert.Equal(0u, ServiceLookup.Get<IComRuntime>().Release(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IComRuntime>().Wrap<IMMDevice>(0));
    }

    [Fact]
    public void TheModulePatcherReadsImagesAndResolvesExports()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        nint kernel32 = ServiceLookup.Get<IImagePatcher>().FindModule("kernel32.dll");
        ReadOnlySpan<byte> image = ServiceLookup.Get<IImagePatcher>().MappedImage(kernel32);
        Assert.Equal((byte)'M', image[0]);
        Assert.Equal((byte)'Z', image[1]);
        Assert.NotEqual(0, ServiceLookup.Get<IImagePatcher>().ResolveExport(kernel32, "GetProcAddress"));
        Assert.Equal(0, ServiceLookup.Get<IImagePatcher>().ResolveExport(kernel32, "DeniceNoSuchExport"));
        Assert.NotEqual(0, ServiceLookup.Get<IImagePatcher>().LoadAudioEndpointModule());
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IImagePatcher>().ResolveOrdinal(kernel32, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IImagePatcher>().MappedImage(0).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IImagePatcher>().TryReplaceSlot(0, 0, out _));
    }
}
