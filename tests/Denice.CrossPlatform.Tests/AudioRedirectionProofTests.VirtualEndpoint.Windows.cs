// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Proof;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The proof's audio endpoint source (Denice.CrossPlatform.Windows.Proof): on a host with no render endpoint (hosted
/// runners) it supplies one virtual endpoint, which the redirecting enumerator wraps so its IAudioClient is DENICE's.
/// </summary>
public sealed partial class AudioRedirectionProofTests
{
    [Fact]
    [Trait("Category", "AudioRedirectionProof")]
    [Trait("Category", "Proof")]
    public void WithNoDefaultRenderEndpointTheProofSuppliesItsVirtualOne()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        _ = t.Use<TimeProvider>(InstantWaitClock.Create());
        var redirecting = new RedirectingEnumerator(new VirtualEndpointEnumerator(new FakeEnumerator(), new CefAudioSink()), new CefAudioSink());

        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(0, 0, out nint device));
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        IMMDevice virtualDevice = com.Wrap<IMMDevice>(device);
        _ = com.Release(device);

        Assert.Equal(VirtualEndpointEnumerator.VirtualId, WindowsBrowserAudioTests.Id(virtualDevice));
        WindowsBrowserAudioTests.AssertDeniceClient(virtualDevice);
    }
}
