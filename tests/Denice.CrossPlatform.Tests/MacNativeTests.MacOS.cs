// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.CrossPlatform.MacOS.Desktop;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Objective-C helpers the Cocoa window and the CEF application class are built on, against the real Foundation
/// runtime: no window, display or GPU is needed, so these run on every Mac leg.
/// </summary>
public sealed class MacNativeTests
{
    private const int Utf8Encoding = 4;

    [Fact]
    public void Text_MakesAnNSStringHoldingExactlyTheGivenText()
    {
        // Non-ASCII text proves the UTF-8 marshalling: each UTF-16 unit read back from the NSString must match.
        const string text = "Denice — ünïcødé ✓";
        nint pool = MacNative.Call(MacNative.Class("NSAutoreleasePool"), "new");
        try
        {
            nint native = MacNative.Text(text);

            var read = new StringBuilder();
            for (int index = 0; index < (int)MacNative.Call(native, "length"); index++)
            {
                read.Append((char)(MacNative.Call(native, "characterAtIndex:", index) & 0xFFFF));
            }

            Assert.Equal(text, read.ToString());
            Assert.Equal(Encoding.UTF8.GetByteCount(text), (int)MacNative.Call(native, "lengthOfBytesUsingEncoding:", Utf8Encoding));
        }
        finally
        {
            MacNative.Release(pool);
        }
    }

    [Fact]
    public void Call_PassesItsArgumentAndReleaseGivesUpOneReference()
    {
        nint pool = MacNative.Call(MacNative.Class("NSAutoreleasePool"), "new");
        try
        {
            nint array = MacNative.Call(MacNative.Class("NSMutableArray"), "new");
            nint item = MacNative.Call(MacNative.Class("NSObject"), "new");
            _ = MacNative.Call(array, "addObject:", item);

            Assert.Equal(1, (int)MacNative.Call(array, "count"));
            Assert.Equal(item, MacNative.Call(array, "firstObject"));
            Assert.Equal(2, (int)MacNative.Call(item, "retainCount"));

            MacNative.Release(item);
            Assert.Equal(1, (int)MacNative.Call(item, "retainCount"));
            MacNative.Release(array);
            MacNative.Release(0);
        }
        finally
        {
            MacNative.Release(pool);
        }
    }

    [Fact]
    public void Class_RefusesABlankNameAndFindsNoUnknownClass()
    {
        Assert.Throws<ArgumentException>(() => MacNative.Class(" "));
        Assert.Equal(nint.Zero, MacNative.Class("DeniceNoSuchClass"));
        Assert.NotEqual(nint.Zero, MacNative.Class("NSObject"));
    }
}
