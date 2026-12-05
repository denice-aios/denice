// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Objective-C runtime owner the Cocoa window and the CEF application class are built on
/// (<see cref="IObjectiveCRuntime"/>, Denice.CrossPlatform.MacOS.Native), against the real Foundation runtime: no window,
/// display or GPU is needed, so these run on every Mac leg.
/// </summary>
public sealed class MacNativeTests
{
    private const int Utf8Encoding = 4;

    [Fact]
    public void Text_MakesAnNSStringHoldingExactlyTheGivenText()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();

        // Non-ASCII text proves the UTF-8 marshalling: each UTF-16 unit read back from the NSString must match.
        const string text = "Denice — ünïcødé ✓";
        nint pool = runtime.Call(runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            nint native = runtime.NewString(text);

            var read = new StringBuilder();
            for (int index = 0; index < (int)runtime.Call(native, "length"); index++)
            {
                read.Append((char)(runtime.Call(native, "characterAtIndex:", index) & 0xFFFF));
            }

            Assert.Equal(text, read.ToString());
            Assert.Equal(Encoding.UTF8.GetByteCount(text), (int)runtime.Call(native, "lengthOfBytesUsingEncoding:", Utf8Encoding));
        }
        finally
        {
            runtime.Release(pool);
        }
    }

    [Fact]
    public void Call_PassesItsArgumentAndReleaseGivesUpOneReference()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = runtime.Call(runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            nint array = runtime.Call(runtime.Class("NSMutableArray"), "new");
            nint item = runtime.Call(runtime.Class("NSObject"), "new");
            _ = runtime.Call(array, "addObject:", item);

            Assert.Equal(1, (int)runtime.Call(array, "count"));
            Assert.Equal(item, runtime.Call(array, "firstObject"));
            Assert.Equal(2, (int)runtime.Call(item, "retainCount"));

            runtime.Release(item);
            Assert.Equal(1, (int)runtime.Call(item, "retainCount"));
            runtime.Release(array);
            runtime.Release(0);
        }
        finally
        {
            runtime.Release(pool);
        }
    }

    [Fact]
    public void Class_RefusesABlankNameAndFindsNoUnknownClass()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        Assert.Throws<ArgumentException>(() => runtime.Class(" "));
        Assert.Equal(nint.Zero, runtime.Class("DeniceNoSuchClass"));
        Assert.NotEqual(nint.Zero, runtime.Class("NSObject"));
    }
}
