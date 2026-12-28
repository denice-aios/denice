// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>The real loopback application server attempt and the bundled startup page.</summary>
public sealed class ApplicationServerTests
{
    [Fact]
    public async Task AStartedServerAnswersItsHealthCheckUntilDisposed()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        IRunningApplication server = await ServiceLookup.Get<IApplicationHost>().StartAsync(new ApplicationEndpoints(), CancellationToken.None);
        Uri address = server.Address;
        try
        {
            address.IsLoopback.Should().BeTrue();
            (await server.ProbeAsync(TimeSpan.FromSeconds(5), CancellationToken.None)).Should().BeTrue();
            server.Stopping.IsCancellationRequested.Should().BeFalse();
        }
        finally
        {
            await server.DisposeAsync();
        }

        (await server.ProbeAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task AStartCancelledBeforeItBeginsThrows()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Func<Task> start = () => ServiceLookup.Get<IApplicationHost>().StartAsync(new ApplicationEndpoints(), cancelled.Token);
        await start.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void TheStartupPageIsASelfContainedDataUrlThatShowsTheFragmentAsText()
    {
        Uri page = StartupPage.Address;
        page.Scheme.Should().Be("data");
        string payload = page.AbsoluteUri[(page.AbsoluteUri.IndexOf(',', StringComparison.Ordinal) + 1)..];
        string html = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        html.Should().Be(StartupPage.Html);
        html.Should().Contain("hashchange").And.Contain("textContent").And.NotContain("innerHTML").And.NotContain("http");
    }

    [Fact]
    public void TheStartupPageCarriesTheScreensTokensAndLayoutInlineAndReportsTheNoneOrbSlot()
    {
        string html = StartupPage.Html;
        html.Should().Contain(ScreenAssets.Text(ScreenAssets.ComponentsCss))
            .And.Contain(ScreenAssets.Text(ScreenAssets.LayoutDataJs))
            .And.Contain(ScreenAssets.Text(ScreenAssets.LayoutJs))
            .And.Contain(ScreenAssets.Text(ScreenAssets.HostJs))
            .And.Contain("var g = DeniceLayout.compute('none', innerWidth, innerHeight, { speech: false });")
            .And.Contain("DeniceHost.orb(g.orb, g.orbArea);")
            .And.NotContain("DeniceHost.motion", "the host reads the OS's Reduce Motion setting itself");
        html.IndexOf("window.DeniceLayoutData =", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("window.DeniceLayout =", StringComparison.Ordinal), "the layout numbers are set before layout.js runs");
        html.Should().NotContain("<script src", "the startup page loads without the server");
    }

    [Fact]
    public async Task TheApplicationPageIsTheScreenAndEveryScreenFileIsServedWithItsType()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        IRunningApplication server = await ServiceLookup.Get<IApplicationHost>().StartAsync(new ApplicationEndpoints(), CancellationToken.None);
        try
        {
            using var client = new HttpClient { BaseAddress = server.Address };
            string page = await client.GetStringAsync(new Uri("/", UriKind.Relative));
            page.Should().Be(ApplicationPage.Html);
            foreach (string name in new[] { ScreenAssets.ComponentsCss, ScreenAssets.LayoutDataJs, ScreenAssets.LayoutJs, ScreenAssets.HostJs, ScreenAssets.ChannelJs, ScreenAssets.ComponentsJs, ScreenAssets.ScreenJs })
            {
                page.Should().Contain("/screen/" + name);
            }

            ScreenAssets.Names.Should().Contain(["icons/os/apple.svg", "icons/os/windows.svg", "icons/os/ubuntu.svg", "icons/os/ubuntu-tag.svg", "icons/os/tux.svg",
                "icons/cpu/intel.svg", "icons/cpu/amd.svg", "icons/cpu/qualcomm.svg", "icons/cpu/arm.svg"]);
            foreach (string name in ScreenAssets.Names)
            {
                using HttpResponseMessage response = await client.GetAsync(new Uri("/screen/" + name, UriKind.Relative));
                response.IsSuccessStatusCode.Should().BeTrue(name);
                response.Content.Headers.ContentType!.MediaType.Should().Be(MediaType(name), name);
                response.Content.Headers.ContentType.CharSet.Should().Be("utf-8", name);
                (await response.Content.ReadAsStringAsync()).Should().Be(ScreenAssets.Text(name));
            }

            foreach (string missing in new[] { "pages.js", "icons/os/missing.svg", "icons/apple.svg", "icons/os" })
            {
                using HttpResponseMessage response = await client.GetAsync(new Uri("/screen/" + missing, UriKind.Relative));
                response.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound, missing);
            }
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public void EveryScreenFileTypeHasItsContentTypeAndNoOtherTypeIsServed()
    {
        ScreenAssets.ContentType("a.css").Should().Be("text/css; charset=utf-8");
        ScreenAssets.ContentType("a.js").Should().Be("text/javascript; charset=utf-8");
        ScreenAssets.ContentType("icons/os/a.svg").Should().Be("image/svg+xml; charset=utf-8");
        new Action(() => ScreenAssets.ContentType("a.html")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheScreenStartsInNoneWithoutSpeechAndOpensTheEmptyDiagnosticsDisplayInGoldenRight()
    {
        string screen = ScreenAssets.Text(ScreenAssets.ScreenJs);
        screen.Should().Contain("mode: 'none'")
            .And.Contain("speech: false")
            .And.Contain("hostDrawn: true")
            .And.Contain("display: { content: 'empty' }")
            .And.Contain("const opensIn = 'goldenRight'")
            .And.Contain("onDiagnostics: (open) => shell.set({ mode: open ? opensIn : 'none' })")
            .And.Contain("shell.warmDisplay(opensIn)")
            .And.Contain("onRect: window.DeniceHost.orb")
            .And.NotContain("DeniceHost.motion", "the host reads the OS's Reduce Motion setting itself");
        screen.Should().Contain("window.DeniceChannel.connect({ endpoint: 'screen'")
            .And.Contain("channel.handle('diagnostics.open'")
            .And.Contain("channel.handle('diagnostics.close'")
            .And.Contain("channel.handle('diagnostics.show'")
            .And.Contain("channel.handle('diagnostics.drawn'")
            .And.Contain("shell.el.append(credits.el)");
        ScreenAssets.Text(ScreenAssets.HostJs).Should().Contain("'denice:orb '").And.NotContain("denice:motion", "the host reads the OS's Reduce Motion setting itself");
        ScreenAssets.Text(ScreenAssets.LayoutDataJs).Should().StartWith("window.DeniceLayoutData = {").And.Contain("\"orbHeight\": 0.36");
        ScreenAssets.TryFind("missing.js", out string text, out string type).Should().BeFalse();
        text.Should().BeEmpty();
        type.Should().BeEmpty();
    }

    private static string MediaType(string name) => System.IO.Path.GetExtension(name) switch
    {
        ".css" => "text/css",
        ".js" => "text/javascript",
        _ => "image/svg+xml",
    };
}
