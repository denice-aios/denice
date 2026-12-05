// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser helper this OS's browser names as CEF's subprocess program: its path is the loader protocol's for this OS
/// (eng/loader-protocol.json, <c>browser.helper</c>), and every desktop build puts it there beside CEF
/// (eng/desktop-native.targets), so this test assembly's own output holds it.
/// </summary>
public sealed class BrowserHelperTests
{
    [Fact]
    public void TheHostsHelper_IsTheProtocolsHelperForAnOs_AndTheBuildPutItBesideCef()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        string helper = ServiceLookup.Get<IChromiumHost>().BrowserHelper;

        Assert.Contains(helper, ProtocolHelpers());
        Assert.True(ServiceLookup.Get<IFileReader>().Exists(Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), helper)), helper);
    }

    private static List<string> ProtocolHelpers() =>
        [.. LoaderProtocolSpec.Read().GetProperty("browser").GetProperty("helper").EnumerateObject().Select(os => os.Value.GetString()!)];
}
