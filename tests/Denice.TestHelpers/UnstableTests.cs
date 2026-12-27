// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The listing of a test assembly's unstable tests, one line per <see cref="UnstableAttribute"/>: the test's full name, the
/// cause, its issue and its signature, tab-separated. Every test project's entry point writes it when it is started with
/// the one argument <see cref="Listing"/>; eng/rerun-unstable-tests.py reads it after a failed run. The same entry point
/// writes the assembly's test catalog when started with <see cref="TestCatalog.Argument"/> instead.
/// </summary>
public static class UnstableTests
{
    /// <summary>The test executable's argument that writes the listing.</summary>
    public const string Listing = "unstable-tests";

    /// <summary>
    /// Writes the listing of <paramref name="assembly"/> when <paramref name="args"/> ask for it with <see cref="Listing"/>,
    /// or its test catalog (<see cref="TestCatalog"/>) when they ask for it with <see cref="TestCatalog.Argument"/>.
    /// </summary>
    /// <param name="args">The test executable's arguments.</param>
    /// <param name="assembly">The test assembly.</param>
    /// <returns>Whether the arguments asked for the listing or the catalog, which is then written.</returns>
    public static bool Listed(IReadOnlyList<string> args, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(args);
        Func<Assembly, IEnumerable<string>>? listing = args switch
        {
            [Listing] => Lines,
            [TestCatalog.Argument] => tests => [TestCatalog.Json(tests)],
            _ => null,
        };
        if (listing is null)
        {
            return false;
        }

        using TestLayer layer = TestLookup.BeginForProcess(Unfaked.Production);
        IConsole console = ServiceLookup.Get<IConsole>();
        foreach (string line in listing(assembly))
        {
            console.WriteLine(line);
        }

        return true;
    }

    /// <summary>Gets the listing's lines for a test assembly, in order of test name.</summary>
    /// <param name="assembly">The test assembly.</param>
    /// <returns>One line per cause of each unstable test.</returns>
    /// <exception cref="InvalidOperationException">A cause, issue or signature is empty or holds a tab or a line break.</exception>
    public static IEnumerable<string> Lines(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return Lines(assembly.GetTypes());
    }

    /// <summary>Gets the listing's lines for test classes, in order of test name.</summary>
    /// <param name="types">The test classes.</param>
    /// <returns>One line per cause of each unstable test.</returns>
    /// <exception cref="InvalidOperationException">A cause, issue or signature is empty or holds a tab or a line break.</exception>
    public static IEnumerable<string> Lines(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return types
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(method => method.GetCustomAttributes<UnstableAttribute>().Select(flag => Line(method.DeclaringType!.FullName + "." + method.Name, flag)))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string Line(string test, UnstableAttribute flag)
    {
        string[] fields = [flag.Cause, flag.Issue, flag.Signature];
        if (fields.Any(field => string.IsNullOrWhiteSpace(field) || field.IndexOfAny(['\t', '\r', '\n']) >= 0))
        {
            throw new InvalidOperationException("The Unstable flag of " + test + " needs a cause, an issue and a signature, each one line without tabs.");
        }

        return string.Join('\t', [test, .. fields]);
    }
}
