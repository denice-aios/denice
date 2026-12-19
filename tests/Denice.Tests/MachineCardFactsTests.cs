// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The Diagnostics cards' facts read from the machine facts, as diagnostics.html writes the three real readings, with a
/// missing fact sent as Unknown with its reason and a fact that does not apply left out; and the script's display port
/// showing a card on the real Diagnostics screen.
/// </summary>
public sealed class MachineCardFactsTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void TheMacOsCardNamesTheMajorVersionTheBuildAndDarwin()
    {
        OsFacts os = MachineCardFacts.Read(Os(OperatingSystemType.MacOS, "macOS", "Tahoe", "26.6.2", "25G83", "25.6.0"), Cpu()).Os;

        os.Should().Be(new OsFacts(CardFact.Known("macOS 26"), CardFact.Known("26.6.2 (25G83)"), CardFact.Known("Darwin 25.6.0"), LogoBrand.Apple, CardFact.Known("Tahoe")));
    }

    [Fact]
    public void TheWindowsCardNamesTheBrandTheVersionAndTheNtKernel()
    {
        OperatingSystemFacts facts = Os(OperatingSystemType.Windows, "Windows Server 2022", null, "10.0.20348.5873", "20348", "20348") with
        {
            UpdateRevision = new MachineFact<int>(5873),
        };

        OsFacts os = MachineCardFacts.Read(facts, Cpu()).Os;

        os.Should().Be(new OsFacts(
            CardFact.Known("Windows Server 2022"),
            CardFact.Known("10.0.20348.5873"),
            CardFact.Known("NT 10.0.20348"),
            LogoBrand.Windows,
            UpdateRevision: CardFact.Known("5873")));
    }

    [Fact]
    public void AWindowsUpdateRevisionThatCouldNotBeReadIsUnknownWithItsReason()
    {
        const string Unread = @"The registry has no SOFTWARE\Microsoft\Windows NT\CurrentVersion\UBR value.";
        OperatingSystemFacts facts = Os(OperatingSystemType.Windows, "Windows Server 2022", null, "10.0.20348", "20348", "20348") with
        {
            UpdateRevision = new MachineFact<int>(MachineFactState.Unknown, Unread),
        };

        OsFacts os = MachineCardFacts.Read(facts, Cpu()).Os;

        os.UpdateRevision.Should().Be(CardFact.Missing(Unread));
        os.Version.Should().Be(CardFact.Known("10.0.20348"));
        MessageJson.Write(new DiagnosticsFacts(os, MachineCardFacts.Read(facts, Cpu()).Cpu), ScreenJson.Default.DiagnosticsFacts)["os"]!["updateRevision"]!
            .ToJsonString().Should().Be(new JsonObject { ["unknown"] = Unread }.ToJsonString());
    }

    [Theory]
    [InlineData(OperatingSystemType.MacOS)]
    [InlineData(OperatingSystemType.Linux)]
    public void OffWindowsTheCardSendsNoUpdateRevision(OperatingSystemType type) =>
        MachineCardFacts.Read(Os(type, "Ubuntu", "noble", "24.04", "25G83", "6.17.0"), Cpu()).Os.UpdateRevision.Should().BeNull();

    [Theory]
    [InlineData("Ubuntu", LogoBrand.Ubuntu)]
    [InlineData("Fedora Linux", LogoBrand.Tux)]
    public void TheLinuxCardNamesTheDistributionAndItsVersion(string brand, LogoBrand logo)
    {
        OsFacts os = MachineCardFacts.Read(Os(OperatingSystemType.Linux, brand, "noble", "24.04", null, "6.17.0-1011-azure"), Cpu()).Os;

        os.Should().Be(new OsFacts(CardFact.Known(brand + " 24.04"), CardFact.Known("24.04"), CardFact.Known("Linux 6.17.0-1011-azure"), logo, CardFact.Known("noble")));
    }

    [Fact]
    public void AnUnknownFactKeepsItsReasonOnTheCard()
    {
        var unknown = new MachineFact<string>(MachineFactState.Unknown, "The OS does not report it.");
        OperatingSystemFacts facts = Os(OperatingSystemType.MacOS, "macOS", "Tahoe", "26.6.2", "25G83", "25.6.0") with { Build = unknown };

        OsFacts os = MachineCardFacts.Read(facts, Cpu()).Os;

        os.Version.Should().Be(CardFact.Missing("The OS does not report it."));
        os.Name.Should().Be(CardFact.Known("macOS 26"));
    }

    [Fact]
    public void TheCpuCardNamesTheChipItsCoresThreadsAndArchitecture()
    {
        CpuFacts cpu = MachineCardFacts.Read(Os(OperatingSystemType.MacOS, "macOS", "Tahoe", "26.6.2", "25G83", "25.6.0"), Cpu()).Cpu;

        CardFact model = CardFact.Known("Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz");
        cpu.Should().Be(new CpuFacts(CardFact.Known("Intel"), CardFact.Known("Core i9-9980HK"), CardFact.Known("8"), CardFact.Known("16"), CardFact.Known("x64"), LogoBrand.Intel, model));
    }

    [Fact]
    public void AMakerWithNoLogoHasNone()
    {
        ProcessorFacts processor = Cpu() with { Manufacturer = new MachineFact<string>("Other") };

        MachineCardFacts.Read(Os(OperatingSystemType.Linux, "Ubuntu", "noble", "24.04", null, "6.17.0"), processor).Cpu.Brand.Should().BeNull();
    }

    [Fact]
    public async Task TheDisplayPortShowsTheCardOnTheDiagnosticsScreen()
    {
        // The display port is shared in production, so the test opens a fresh one of its own on its layer.
        using TestLayer t = TestLookup.Begin(Unfaked.Production)
            .Use<TimeProvider>(new FakeTimeProvider())
            .Shared(_ => new DiagnosticsDisplay())
            .Shared<IDiagnosticsDisplay>(l => l.Get<DiagnosticsDisplay>());
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        var screen = DiagnosticsScreen.Create(channel);
        screen.AttachDisplay();
        IDiagnosticsDisplay display = ServiceLookup.Get<IDiagnosticsDisplay>();
        var page = new MemoryConnection();
        Task run = channel.Endpoint().Run(page.Connection, CancellationToken.None);
        _ = await page.NextAsync();
        screen.ShowFacts(MachineCardFacts.Read(Os(OperatingSystemType.MacOS, "macOS", "Tahoe", "26.6.2", "25G83", "25.6.0"), Cpu()));
        _ = await page.NextAsync();

        Task showing = display.ShowAsync(DiagnosticsCard.Cpu, message: null, CancellationToken.None);
        JsonObject open = await page.NextAsync();
        ((string?)open["name"]).Should().Be("diagnostics.open", "showing a card first asks the page to open Diagnostics");
        page.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = open["id"]!.DeepClone(), ["body"] = new JsonObject() });
        JsonObject view = await page.NextAsync();
        ((string?)view["name"]).Should().Be("diagnostics.view");
        ((bool?)view["body"]!["open"]).Should().BeTrue();
        JsonObject show = await page.NextAsync();
        ((string?)show["name"]).Should().Be("diagnostics.show");
        show["body"]!.ToJsonString().Should().Be("""{"key":"cpu","card":"cpu"}""");
        page.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = show["id"]!.DeepClone(), ["body"] = new JsonObject() });
        await showing;

        page.Close();
        await run;
    }

    private static OperatingSystemFacts Os(OperatingSystemType type, string brand, string? release, string version, string? build, string kernel) => new(
        new MachineFact<OperatingSystemType>(type),
        new MachineFact<string>(brand),
        Fact(release),
        new MachineFact<string>(version),
        Fact(build),
        new MachineFact<int>(MachineFactState.NotApplicable, null),
        new MachineFact<string>(kernel));

    private static ProcessorFacts Cpu() => new(
        new MachineFact<Architecture>(Architecture.X64),
        new MachineFact<Architecture>(Architecture.X64),
        new MachineFact<string>("GenuineIntel"),
        new MachineFact<string>("Intel"),
        new MachineFact<string>("Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz"),
        new MachineFact<string>("Core i9-9980HK"),
        new MachineFact<int>(8),
        new MachineFact<int>(16),
        new MachineFact<int>(MachineFactState.NotApplicable, null),
        new MachineFact<int>(MachineFactState.NotApplicable, null));

    private static MachineFact<string> Fact(string? value) => value is null ? new MachineFact<string>(MachineFactState.NotApplicable, null) : new MachineFact<string>(value);
}
