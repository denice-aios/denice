// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using System.Text.Json;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The one definition of the loader protocol, <c>eng/loader-protocol.json</c>, read from the repository the test runs in,
/// so a test can hold the .NET side's values to it.
/// </summary>
public static class LoaderProtocolSpec
{
    /// <summary>Reads the protocol through the current layer's file reader and environment.</summary>
    /// <returns>The protocol's root element.</returns>
    /// <exception cref="InvalidOperationException">The test does not run inside the repository.</exception>
    public static JsonElement Read()
    {
        IFileReader reader = ServiceLookup.Get<IFileReader>();
        string? directory = ServiceLookup.Get<IEnvironment>().GetBaseDirectory();
        while (directory is not null && !reader.Exists(Path.Combine(directory, "eng", "loader-protocol.json")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd('/', '\\'));
        }

        if (directory is null)
        {
            throw new InvalidOperationException("eng/loader-protocol.json was not found: the test must run inside the repository.");
        }

        using JsonDocument document = JsonDocument.Parse(reader.ReadAllText(Path.Combine(directory, "eng", "loader-protocol.json")));
        return document.RootElement.Clone();
    }
}
