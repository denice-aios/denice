// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers.Tests;

/// <summary>
/// The fixture text the service rules (DN0024, DN0044 and DN0045) and the lookup rules (DN0017, DN0042) share, spelled
/// once: the lookup's types as the rules recognise them, an interface with a class that implements it, a class with no
/// interface, and a COM interface. None of them is a service until a registration locates it: <see cref="Located"/>
/// locates the interface, the class its factory makes, and the clock. One compiled into <see cref="LookupAssembly"/> is the
/// real lookup.
/// </summary>
internal static class ServiceRuleSources
{
    /// <summary>
    /// The lookup's registrar, resolver and process-wide entry, by namespace and name, as the registration method's shape
    /// and the lookup's <c>Start</c> and <c>Get</c> are recognised, and the two attributes the located generator writes.
    /// </summary>
    internal const string Lookup = """
        namespace Denice.Composition
        {
            public abstract class Resolver
            {
                public T Get<T>() where T : class => null!;
            }

            public abstract class Registrar
            {
                public void Shared<T>(System.Func<Resolver, T> make) where T : class { }

                public void Each<T>(System.Func<Resolver, T> make) where T : class { }
            }

            [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class LocatedAttribute : System.Attribute
            {
                public LocatedAttribute(System.Type type) => Type = type;

                public System.Type Type { get; }
            }

            [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class LocatedImplementationAttribute : System.Attribute
            {
                public LocatedImplementationAttribute(System.Type type) => Type = type;

                public System.Type Type { get; }
            }

            public static class ServiceLookup
            {
                public static Resolver Start(System.Action<Registrar> register) => null!;

                public static T Get<T>() where T : class => null!;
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

    /// <summary>
    /// The Register method body that locates <c>IFoo</c> (made as <c>Foo</c>, so <c>Foo</c> is located too) and the clock,
    /// <c>System.TimeProvider</c>, as production's registrations do.
    /// </summary>
    internal const string LocatesFooAndClock = "r.Shared<IFoo>(_ => new Foo()); r.Shared<System.TimeProvider>(_ => System.TimeProvider.System);";

    /// <summary>The assembly name every fixture is compiled into unless it tests another kind of assembly.</summary>
    internal const string DeniceAssembly = "Denice.Engine";

    /// <summary>The lookup's own assembly name: <see cref="Lookup"/> compiled into it is the real lookup, by namespace, name
    /// and assembly.</summary>
    internal const string LookupAssembly = "Denice.Composition";

    /// <summary>Gets the fixture types with <see cref="LocatesFooAndClock"/> registered: <c>IFoo</c>, <c>Foo</c> and the
    /// clock are services.</summary>
    internal static string Located => Registration(LocatesFooAndClock);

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
