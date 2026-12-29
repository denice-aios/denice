// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The application server's evidence (<see cref="ServerEvidence"/>): the supervisor's ready snapshot bound to the page shown,
/// read from the session's snapshot and the page watch, never from a status reason.
/// </summary>
public sealed class ServerEvidenceTests
{
    private static readonly Uri Address = new("http://127.0.0.1:5000/");

    [Fact]
    public void AReadySnapshot_WhoseRevisionsPageAnsweredItsCheck_IsTheEvidence_AtThatChecksMoment()
    {
        using TestLayer layer = Begin(out ServerEvidence server, out ApplicationPageWatch page, out StrongBox<ApplicationPageState> session);
        session.Value = new ApplicationPageState(4, Address, null);
        page.Changed(4);
        page.Ready(4, 1234);

        server.Current.Should().Be(new StatusIdentity(4, 0, 1234));
        server.Describe(server.Current!.Value).Should().Be("server revision 4 with a ready address", "the words never carry the address");
    }

    [Theory]
    [InlineData("no ready address")]
    [InlineData("a newer revision published")]
    [InlineData("the page of another revision")]
    [InlineData("no page ready")]
    public void AnythingElse_IsNoEvidence(string change)
    {
        using TestLayer layer = Begin(out ServerEvidence server, out ApplicationPageWatch page, out StrongBox<ApplicationPageState> session);
        session.Value = new ApplicationPageState(4, Address, null);
        page.Changed(4);
        page.Ready(4, 1234);

        switch (change)
        {
            case "no ready address":
                session.Value = new ApplicationPageState(5, null, "The DENICE server stopped.");
                break;
            case "a newer revision published":
                session.Value = new ApplicationPageState(6, Address, null);
                break;
            case "the page of another revision":
                page.Changed(3);
                page.Ready(3, 1300);
                break;
            default:
                page.Changed(4);
                break;
        }

        server.Current.Should().BeNull(change + " names no server attempt the page shows");
    }

    [Fact]
    public void BeforeTheRunHandsItItsSession_ThereIsNoEvidence()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Shared(_ => new ApplicationPageWatch()).Shared(_ => new DesktopRunSession());

        new ServerEvidence().Current.Should().BeNull();
    }

    [Fact]
    public void AFreshObservationWanted_IsTheShownPagesCheckAgain()
    {
        using TestLayer layer = Begin(out ServerEvidence server, out ApplicationPageWatch page, out StrongBox<ApplicationPageState> session);
        session.Value = new ApplicationPageState(4, Address, null);
        page.Changed(4);
        page.Ready(4, 1234);

        server.WantFresh(2000);

        page.FreshWanted.Should().BeTrue("the server's binding is renewed by the page shown answering its check again");
    }

    private static TestLayer Begin(out ServerEvidence server, out ApplicationPageWatch page, out StrongBox<ApplicationPageState> session)
    {
        TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use(RecordingStatus.Create(new StatusLog())).Shared(_ => new ApplicationPageWatch()).Shared(_ => new DesktopRunSession());
        server = new ServerEvidence();
        page = ServiceLookup.Get<ApplicationPageWatch>();
        var snapshot = new StrongBox<ApplicationPageState>(new ApplicationPageState(0, null, null));
        session = snapshot;
        ServiceLookup.Get<DesktopRunSession>().Follow(SnapshotSession.Create(() => snapshot.Value!));
        return layer;
    }
}
