// Copyright (c) Denice.ai. All rights reserved.

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Engine;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The bundled speech extension, shipped unchanged: its pinned ID, its content script and worker, and page speech
/// attaching the speech bridge to a real application session around a browser run.
/// </summary>
public sealed class SpeechExtensionTests
{
    [Fact]
    public void Manifest_IsMv3WithAPinnedKeyTheContentScriptOnLoopbackPagesAndNoManifestVoice()
    {
        JsonNode manifest = JsonNode.Parse(Bundled(SpeechExtension.ManifestFile))!;
        Assert.Equal(3, (int)manifest["manifest_version"]!);
        Assert.Equal(["ttsEngine", "tts", "storage"], manifest["permissions"]!.AsArray().Select(item => (string)item!));
        Assert.Equal(["http://127.0.0.1/*"], manifest["host_permissions"]!.AsArray().Select(item => (string)item!));
        Assert.Equal(SpeechExtension.WorkerFile, (string)manifest["background"]!["service_worker"]!);
        JsonNode script = manifest["content_scripts"]!.AsArray().Single()!;
        Assert.Equal(["http://127.0.0.1/*"], script["matches"]!.AsArray().Select(item => (string)item!));
        Assert.Equal([SpeechExtension.ContentScriptFile], script["js"]!.AsArray().Select(item => (string)item!));
        Assert.Empty(manifest["tts_engine"]!["voices"]!.AsArray());
    }

    [Fact]
    public void Key_DerivesTheExtensionIdTheEndpointAllows()
    {
        // Chromium's ID: the first 16 bytes of SHA-256 of the key's DER bytes, as hexadecimal digits mapped 0-f to a-p.
        byte[] key = Convert.FromBase64String((string)JsonNode.Parse(Bundled(SpeechExtension.ManifestFile))!["key"]!);
        string id = string.Concat(SHA256.HashData(key).Take(16).Select(value => $"{(char)('a' + (value >> 4))}{(char)('a' + (value & 15))}"));
        Assert.Equal(SpeechExtension.Id, id);
        Assert.Equal(SpeechExtension.Origin, "chrome-extension://" + id);
        using RSA rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(key, out int read);
        Assert.Equal((key.Length, 2048), (read, rsa.KeySize));
    }

    [Fact]
    public void Scripts_ReadTheTokenSameOriginAndConnectTheWorkerToTheApplicationServer()
    {
        string content = Bundled(SpeechExtension.ContentScriptFile);
        Assert.Contains("fetch('/health'", content, StringComparison.Ordinal);
        Assert.Contains("fetch('/platform/speech/token'", content, StringComparison.Ordinal);
        Assert.Contains("chrome.storage.local.set({ denice: { origin: location.origin, token } })", content, StringComparison.Ordinal);
        string worker = Bundled(SpeechExtension.WorkerFile);
        Assert.Contains("const PATH = '/platform/speech';", worker, StringComparison.Ordinal);
        Assert.Contains("const KEEPALIVE_MS = 20000;", worker, StringComparison.Ordinal);
        Assert.Contains("const TYPES = ['start', 'word', 'end', 'error', 'pause', 'resume'];", worker, StringComparison.Ordinal);
        Assert.Contains("engine.updateVoices(", worker, StringComparison.Ordinal);
        Assert.Contains("chrome.storage.onChanged.addListener(", worker, StringComparison.Ordinal);
        Assert.Contains("chrome.storage.local.get('denice').then(stored => connect(stored.denice));", worker, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PageSpeech_Start_AttachesTheBridgeToTheApplicationServerAndStopDetachesItAndReleasesTheEngine()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        var core = new Browser.MixerCore();
        using var engine = new StubSpeechEngine();
        var speech = new PageSpeech(engine, core, services.FileSystem, services.Random, services.Environment.GetBaseDirectory());
        IApplicationSession session = ApplicationSupervisor.Create(services.Clock, null);
        try
        {
            session.Start();
            Uri page = await RestartingApplicationTests.ReadyAsync(session, services.Clock, null);
            speech.Start(session, services.Clock);
            Assert.Equal(Path.Combine(services.Environment.GetBaseDirectory(), SpeechExtension.DirectoryName), speech.ExtensionDirectory);
            using var http = new HttpClient();
            Assert.Matches("^[0-9a-f]{32}$", await http.GetStringAsync(new Uri(page, "/platform/speech/token")));
            _ = Assert.Throws<InvalidOperationException>(() => speech.Start(session, services.Clock));
            Assert.Null(core.Failure);

            speech.Stop();
            Assert.Null(speech.ExtensionDirectory);
            Assert.True(engine.Disposed);
            using HttpResponseMessage detached = await http.GetAsync(new Uri(page, "/platform/speech/token"));
            Assert.Equal(System.Net.HttpStatusCode.NotFound, detached.StatusCode);
        }
        finally
        {
            session.RequestStop();
            await session.Stopped;
        }
    }

    [Fact]
    public void PageSpeech_WithoutTheBundledExtensionOrVoicesOrWhenSpeechIsAttached_LoadsNoExtensionAndReportsPageSpeechUnavailable()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        IApplicationSession session = FixedApplicationSession.Create(new Uri("http://127.0.0.1:9/"));
        string empty = services.FileSystem.GetDirectoryWriter().CreateTempSubdirectory("speech-no-bundle-");
        var core = new Browser.MixerCore();
        using var engine = new StubSpeechEngine();
        var speech = new PageSpeech(engine, core, services.FileSystem, services.Random, empty);
        speech.Start(session, services.Clock);
        Assert.Null(speech.ExtensionDirectory);
        Assert.StartsWith("Linux page speech unavailable: the bundled speech extension has no manifest.json", core.Failure, StringComparison.Ordinal);
        speech.Stop();

        var silent = new Browser.MixerCore();
        using var none = new Voiceless();
        var voiceless = new PageSpeech(none, silent, services.FileSystem, services.Random, services.Environment.GetBaseDirectory());
        voiceless.Start(session, new FakeTimeProvider());
        Assert.Null(voiceless.ExtensionDirectory);
        Assert.Equal("Linux page speech unavailable: the speech engine offers no voices.", silent.Failure);

        IApplicationSession taken = ApplicationSupervisor.Create(services.Clock, null);
        var refused = new Browser.MixerCore();
        using var other = new StubSpeechEngine();
        using IDisposable first = taken.Attach(new SpeechBridge(other, refused, services.Clock, null).Endpoint("first"));
        var second = new PageSpeech(other, refused, services.FileSystem, services.Random, services.Environment.GetBaseDirectory());
        second.Start(taken, services.Clock);
        Assert.Null(second.ExtensionDirectory);
        Assert.Equal("Linux page speech unavailable: An application endpoint named 'speech' is already attached.", refused.Failure);
    }

    [Fact]
    public void Engines_NoneIsShipped()
    {
        using ISpeechEngine? engine = LinuxSpeechEngines.Create();
        Assert.Null(engine);
    }

    private static string Bundled(string file)
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        return services.FileSystem.GetFileReader().ReadAllText(Path.Combine(services.Environment.GetBaseDirectory(), SpeechExtension.DirectoryName, file));
    }

    /// <summary>An engine with no voices.</summary>
    private sealed class Voiceless : ISpeechEngine
    {
        public IReadOnlyList<SpeechVoice> Voices { get; } = [];

        public void Speak(SpeechRequest request, ISpeechEngineSink sink) => sink.OnEnd();

        public void Cancel()
        {
        }

        public void Dispose()
        {
        }
    }
}
