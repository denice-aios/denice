// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser's cache folder follows <c>browser.profile</c>: a folder of that name inside the user data folder's
/// <c>Browser</c> folder, read at use. Moved from the old SettingsFileTests (Denice.Updates' SettingsFile).
/// </summary>
public sealed class BrowserSettingsTests
{
    [Fact]
    public void BrowserProfile_SelectsTheFolderInsideTheUserDataFolder()
    {
        using (TestLayer chosen = TestLookup.Begin(Unfaked.Production))
        {
            chosen.Settings(s => s.Override(BrowserSettings.Profile, "clean-profile"));

            ServiceLookup.Get<IBrowserCachePath>().CachePath().Should().Be(Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", "clean-profile"));
        }

        using TestLayer shipped = TestLookup.Begin(Unfaked.Production);

        ServiceLookup.Get<IBrowserCachePath>().CachePath().Should().Be(Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "Browser", "default"));
    }
}
