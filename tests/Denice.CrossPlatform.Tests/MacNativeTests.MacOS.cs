// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.CrossPlatform.MacOS.Native;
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

    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;

    [Fact]
    public void Text_MakesAnNSStringHoldingExactlyTheGivenText()
    {
        // Non-ASCII text proves the UTF-8 marshalling: each UTF-16 unit read back from the NSString must match.
        const string text = "Denice — ünïcødé ✓";
        nint pool = Runtime.Call(Runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            nint native = Runtime.NewString(text);

            var read = new StringBuilder();
            for (int index = 0; index < (int)Runtime.Call(native, "length"); index++)
            {
                read.Append((char)(Runtime.Call(native, "characterAtIndex:", index) & 0xFFFF));
            }

            Assert.Equal(text, read.ToString());
            Assert.Equal(Encoding.UTF8.GetByteCount(text), (int)Runtime.Call(native, "lengthOfBytesUsingEncoding:", Utf8Encoding));
        }
        finally
        {
            Runtime.Release(pool);
        }
    }

    [Fact]
    public void Call_PassesItsArgumentAndReleaseGivesUpOneReference()
    {
        nint pool = Runtime.Call(Runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            nint array = Runtime.Call(Runtime.Class("NSMutableArray"), "new");
            nint item = Runtime.Call(Runtime.Class("NSObject"), "new");
            _ = Runtime.Call(array, "addObject:", item);

            Assert.Equal(1, (int)Runtime.Call(array, "count"));
            Assert.Equal(item, Runtime.Call(array, "firstObject"));
            Assert.Equal(2, (int)Runtime.Call(item, "retainCount"));

            Runtime.Release(item);
            Assert.Equal(1, (int)Runtime.Call(item, "retainCount"));
            Runtime.Release(array);
            Runtime.Release(0);
        }
        finally
        {
            Runtime.Release(pool);
        }
    }

    [Fact]
    public void Class_RefusesABlankNameAndFindsNoUnknownClass()
    {
        Assert.Throws<ArgumentException>(() => Runtime.Class(" "));
        Assert.Equal(nint.Zero, Runtime.Class("DeniceNoSuchClass"));
        Assert.NotEqual(nint.Zero, Runtime.Class("NSObject"));
    }
}
