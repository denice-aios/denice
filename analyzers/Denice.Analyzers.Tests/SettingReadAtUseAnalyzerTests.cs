// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0046, setting-read-at-use: the value ISettings.Read returns is reported when it goes into a field or property
/// (instance or static, an auto-property, a captured primary-constructor parameter or a record's positional property); read
/// into a local and used, it passes.
/// </summary>
public class SettingReadAtUseAnalyzerTests
{
    // The reader as Denice.Abstractions declares it, compiled into an assembly of that name so the exact type matches.
    private const string Abstractions = """
        namespace Denice.Abstractions.Contracts
        {
            public sealed class Setting<T>
            {
            }

            public interface ISettings
            {
                T Read<T>(Setting<T> setting);
            }
        }
        """;

    private const string Usings = """
        using Denice.Abstractions.Contracts;

        """;

    [Theory]
    [InlineData("private int _port; internal void Load(ISettings s, Setting<int> p) => _port = s.Read(p);", "_port")]
    [InlineData("private static int Port; internal void Load(ISettings s, Setting<int> p) => Port = s.Read(p);", "Port")]
    [InlineData("internal int Port { get; set; } internal void Load(ISettings s, Setting<int> p) => Port = s.Read(p);", "Port")]
    [InlineData("private long _port; internal void Load(ISettings s, Setting<int> p) => _port = s.Read(p);", "_port")]
    [InlineData("private string? _name; internal void Load(ISettings s, Setting<string> p) => _name ??= s.Read(p);", "_name")]
    [InlineData("private string? _name; internal void Load(ISettings s, Setting<string> p, bool b) => _name = b ? s.Read(p) : \"x\";", "_name")]
    [InlineData("private static readonly ISettings S = null!; private readonly int _port = S.Read(new Setting<int>());", "_port")]
    [InlineData("private static readonly ISettings S = null!; internal int Port { get; } = S.Read(new Setting<int>());", "Port")]
    public async Task AReadValueStoredInAFieldOrProperty_IsReported(string members, string name)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(Holder(members)));

        diagnostic.AssertReported(SettingReadAtUseAnalyzer.DiagnosticId);
        Assert.StartsWith($"'{name}' stores the value of ISettings.Read", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReadValuePassedToACapturedPrimaryConstructorParameter_IsReported()
    {
        await AssertStoredThroughConstructorAsync(
            """
            internal sealed class Kept(int port)
            {
                internal int Port() => port;
            }
            """,
            "port");
    }

    [Fact]
    public async Task AReadValuePassedToARecordPositionalParameter_IsReported()
    {
        await AssertStoredThroughConstructorAsync("internal sealed record Kept(int Port);", "Port");
    }

    [Fact]
    public async Task AReadThroughAClassImplementingTheReader_IsReported()
    {
        string source = Usings + """
            internal sealed class Reader : ISettings
            {
                public T Read<T>(Setting<T> setting) => default!;
            }

            internal sealed class Holder
            {
                private int _port;

                internal void Load(Reader r, Setting<int> p) => _port = r.Read(p);
            }
            """;

        Assert.Single(await RunAsync(source));
    }

    [Theory]
    [InlineData("internal int Use(ISettings s, Setting<int> p) { int port = s.Read(p); return port + 1; }")]
    [InlineData("internal int Use(ISettings s, Setting<int> p) => s.Read(p) * 2;")]
    [InlineData("internal static int Uses(int port) => port; internal int Use(ISettings s, Setting<int> p) => Uses(s.Read(p));")]
    [InlineData("private System.Func<int>? _read; internal void Keep(ISettings s, Setting<int> p) => _read = () => s.Read(p);")]
    [InlineData("internal int Port => S.Read(new Setting<int>()); private static readonly ISettings S = null!;")]
    public async Task AReadValueHeldInALocalOrUsed_IsNotReported(string members)
    {
        Assert.Empty(await RunAsync(Holder(members)));
    }

    [Fact]
    public async Task ATypeNamedISettingsOutsideDeniceAbstractions_IsNotTheReader()
    {
        string source = """
            namespace Denice.Abstractions.Contracts
            {
                public sealed class Setting<T>
                {
                }

                public interface ISettings
                {
                    T Read<T>(Setting<T> setting);
                }

                internal sealed class Holder
                {
                    private int _port;

                    internal void Load(ISettings s, Setting<int> p) => _port = s.Read(p);
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<SettingReadAtUseAnalyzer>(source, "Denice.Other"));
    }

    private static async Task AssertStoredThroughConstructorAsync(string kept, string name)
    {
        string source = Usings + kept + """

            internal static class Maker
            {
                internal static Kept Make(ISettings s, Setting<int> p) => new Kept(s.Read(p));
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source).ConfigureAwait(false));

        Assert.StartsWith($"'{name}' stores the value of ISettings.Read", diagnostic.Message(), StringComparison.Ordinal);
    }

    private static string Holder(string members) => Usings + $$"""
        internal sealed class Holder
        {
            {{members}}
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source) =>
        AnalyzerRunner.RunWithReferenceAsync<SettingReadAtUseAnalyzer>(source, "Denice.App", Abstractions, "Denice.Abstractions");
}
