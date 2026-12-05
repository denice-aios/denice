// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The loaded-image lookup behind the Linux browser-audio redirection, against this test process's own images: the
/// runtime's libSystem.Native.so is always loaded. No slot is patched.
/// </summary>
public sealed class ElfJumpSlotsTests
{
    [Fact]
    public void Find_LocatesALoadedImageBySuffix_AndAnswersOnlyForItsOwnImports()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ElfJumpSlots image = ElfJumpSlots.Find("/libSystem.Native.so");

        Assert.EndsWith("/libSystem.Native.so", image.Path, StringComparison.Ordinal);
        Assert.NotEqual(0, image.BaseAddress);
        Assert.Equal(image.Count, image.Names.Count());
        Assert.True(image.RelroStart <= image.RelroEnd);
        Assert.Equal(0, image.Slot("denice_no_such_import"));
        Assert.Throws<InvalidOperationException>(() => image.Patch("denice_no_such_import", 1));
    }

    [Fact]
    public void Find_ForAnImageThatIsNotLoaded_Throws()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.Throws<InvalidOperationException>(() => ElfJumpSlots.Find("/libdenice-not-loaded.so"));
    }
}
