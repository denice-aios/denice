// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The start's transition to Online as production binds it: only the owner's coordinator publishes it.</summary>
public sealed class StartupOnlineTests
{
    [Fact]
    public void ARecordingFixtureCanCreateItsTimelineBeforeTheDesktopStarts()
    {
        using TestLayer platform = TestLookup.BeginReal().Register(PlatformServices.Register);
        TimeProvider clock = InstantWaitClock.Create();
        using TestLayer fixture = QuietStartup.BeforeRecording().Use(clock);

        ServiceLookup.Get<IStartupOnline>().Should().BeOfType<FakeStartupOnline>();
        _ = QuietStartup.Create(clock);
    }

    [Fact]
    public void TheBoundOnlineSourceIsTheOwnersCoordinator_AndNothingPublishesARawSuccessTime()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        ServiceLookup.Get<IStartupOnline>().Should().BeOfType<StartupOnline>("the bound source only asks the owner, and holds nothing to arm or commit with");
        typeof(StartupCoordinator).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(method => method.Name.Contains("Publish", StringComparison.Ordinal))
            .Should().OnlyContain(method => method.GetParameters().Length == 0, "publication takes no time: it is the committed winner's");
        typeof(IStartupOnline).Assembly.GetTypes().Concat(typeof(StartupCoordinator).Assembly.GetTypes())
            .Where(type => type != typeof(StartupOnline) && typeof(IStartupOnline).IsAssignableFrom(type) && !type.IsInterface)
            .Should().BeEmpty("the owner's coordinator, told through StartupOnline, is the only production source of the start's transition");
        typeof(StartupOnline).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Should().BeEmpty("the bound source holds no coordinator and no moment");
    }
}
