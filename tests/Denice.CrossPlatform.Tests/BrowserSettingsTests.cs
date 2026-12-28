// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser's cache folder is fixed: <c>Browser/default</c> inside the user data folder, now that browser.profile is
/// retired; and the browser's GPU copy timeout is a fixed ten seconds, now that browser.gpuCopyTimeoutSeconds is retired.
/// </summary>
public sealed class BrowserSettingsTests
{
    [Fact]
    public void TheCacheFolder_IsBrowserDefault_InsideTheUserDataFolder()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        ServiceLookup.Get<IBrowserCachePath>().CachePath().Should().Be(Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", "default"));
        ServiceLookup.Get<ISettings>().Find("browser.profile").Should().BeNull();
    }

    [Fact]
    public void TheGpuCopyTimeout_IsAFixedTenSeconds()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        BrowserSettings.GpuCopyTimeout.Should().Be(TimeSpan.FromSeconds(10));
        ServiceLookup.Get<ISettings>().Find("browser.gpuCopyTimeoutSeconds").Should().BeNull();
    }
}
