// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The fixture text the service rules (DN0024, DN0044 and DN0045) and the lookup rules (DN0017, DN0042) share, spelled
/// once: the lookup's types as the rules recognise them, an interface with a class that implements it, a class with no
/// interface, and a COM interface. None of them is a service until the binary categories file lists it as located:
/// <see cref="FooAndClock"/> lists the interface, the class that implements it, and the clock, as the build lists what
/// production's registrations locate. One compiled into <see cref="LookupAssembly"/> is the real lookup.
/// </summary>
internal static class ServiceRuleSources
{
    /// <summary>
    /// The lookup's registrar, resolver, lookup interface and process-wide entry, by namespace and name, as the
    /// registration method's shape and the lookup's <c>Start</c> and <c>Get</c> (static, or through
    /// <c>ServiceLookup.Instance</c>) are recognised.
    /// </summary>
    internal const string Lookup = """
        namespace Denice.Composition
        {
            public abstract class Resolver
            {
                public T Get<T>() where T : class => null!;

                public System.Collections.Generic.IReadOnlyList<T> All<T>() where T : class => null!;
            }

            public abstract class Registrar
            {
                public void Shared<T>(System.Func<Resolver, T> make) where T : class { }

                public void Each<T>(System.Func<Resolver, T> make) where T : class { }

                public void Add<T>(T item) where T : class { }
            }

            public interface IServiceLookup
            {
                T Resolve<T>() where T : class;

                System.Collections.Generic.IReadOnlyList<T> ResolveAll<T>() where T : class;
            }

            public static class ServiceLookup
            {
                public static IServiceLookup Instance => null!;

                public static IServiceLookup Start(System.Action<Registrar> register) => null!;

                public static int Run(System.Action<Registrar> register, System.Func<int> app, object report) => 0;

                public static T Get<T>() where T : class => Instance.Resolve<T>();

                public static System.Collections.Generic.IReadOnlyList<T> All<T>() where T : class => Instance.ResolveAll<T>();
            }
        }

        """;

    /// <summary>
    /// An interface, the class that implements it, a class with no interface, and a COM interface.
    /// </summary>
    internal const string Types = """
        namespace App
        {
            public interface IFoo
            {
                void Run();
            }

            internal sealed class Foo : IFoo
            {
                internal Foo()
                {
                }

                public void Run() { }
            }

            internal sealed class Plain
            {
                internal int Count;
            }

            [System.Runtime.InteropServices.ComImport]
            [System.Runtime.InteropServices.Guid("6B29FC40-CA47-1067-B31D-00DD010662DA")]
            [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
            internal interface IComThing
            {
                void Call();
            }
        }

        """;

    /// <summary>The assembly name every fixture is compiled into unless it tests another kind of assembly.</summary>
    internal const string DeniceAssembly = "Denice.Engine";

    /// <summary>The lookup's own assembly name: <see cref="Lookup"/> compiled into it is the real lookup, by namespace, name
    /// and assembly.</summary>
    internal const string LookupAssembly = "Denice.Composition";

    /// <summary>Gets a binary categories file in which a binary locates <c>App.IFoo</c> (made as <c>App.Foo</c>) and the
    /// clock, <c>System.TimeProvider</c>: those three are services.</summary>
    internal static ImmutableArray<AdditionalText> FooAndClock => Locating("Denice.Engine", "App.IFoo, System.TimeProvider", "App.Foo");

    /// <summary>
    /// Gets a binary categories file, in the shape eng/binary-categories.targets writes, in which one binary locates the
    /// given types.
    /// </summary>
    /// <param name="binary">The binary that locates them; it need not be the compilation under analysis or one it references.</param>
    /// <param name="located">The metadata names of the located types, comma-separated.</param>
    /// <param name="implementations">The metadata names of the located implementations, comma-separated.</param>
    /// <returns>The file, as the build hands it to every compilation.</returns>
    internal static ImmutableArray<AdditionalText> Locating(string binary, string located, string implementations)
    {
        string yaml = $"""
            binaries:
              - name: {binary}
                type: production
                language: dotnet
                references: []
                internalsVisibleTo: []
                located: [{located}]
                locatedImplementations: [{implementations}]
            """;
        return ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, yaml));
    }

    /// <summary>The fixture types and an assembly's Register method with the given body.</summary>
    /// <param name="body">The Register method's statements.</param>
    /// <returns>The fixture source.</returns>
    internal static string Registration(string body) => Lookup + Types + $$"""
        namespace App
        {
            internal static class Registration
            {
                internal static void Register(Denice.Composition.Registrar r)
                {
                    {{body}}
                }
            }
        }

        """;
}
