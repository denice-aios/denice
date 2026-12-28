// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Denice.LocatedTypes;

/// <summary>
/// One production project's facts file, written after its compile for one target OS (<see cref="ProjectServiceScan"/>)
/// and read by the join (<see cref="ServiceJoin"/>): a header naming the assembly, the RID, what became of the scan, and
/// every source file read with a hash of its text; then one tab-separated line per trace of <see cref="ServiceTraces"/>.
/// </summary>
/// <param name="Assembly">The assembly the project compiles.</param>
/// <param name="Rid">The target RID the project was compiled for.</param>
/// <param name="Status"><see cref="Scanned"/>, <see cref="NotProduction"/>, or why the scan could not read it.</param>
/// <param name="Sources">Every hand-written source file read, relative to the repository root, with its hash.</param>
/// <param name="Traces">The traces; empty unless scanned.</param>
internal sealed record FactFile(string Assembly, string Rid, string Status, IReadOnlyList<(string Path, string Hash)> Sources, ServiceTraces Traces)
{
    /// <summary>The status of a project the scan read.</summary>
    internal const string Scanned = "scanned";

    /// <summary>The status of a project that is not production, so it has no services.</summary>
    internal const string NotProduction = "not-production";

    /// <summary>The part of a facts file's name before the RID: <c>&lt;assembly&gt;.types.&lt;rid&gt;.tsv</c>.</summary>
    internal const string NameMarker = ".types.";

    /// <summary>The extension of a facts file.</summary>
    internal const string Extension = ".tsv";

    private const char Tab = '\t';

    // The number of fields of each kind of line, its kind included.
    private static readonly Dictionary<string, int> FieldCounts = new(StringComparer.Ordinal)
    {
        ["#assembly"] = 2, ["#rid"] = 2, ["#status"] = 2, ["#source"] = 3,
        ["type"] = 11, ["field"] = 13, ["use"] = 7, ["lookup"] = 7, ["new"] = 5, ["registration"] = 6, ["library"] = 7,
    };

    /// <summary>
    /// Gets the hash written for a source file: the first 16 hex digits of the SHA-256 of its text with every line ending
    /// a line feed, so a Windows checkout (which may convert them) and a Mac or Linux one give the same hash.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns>The hash.</returns>
    internal static string HashOf(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal))))[..16];

    /// <summary>
    /// Gets <paramref name="path"/> relative to the repository root the scan and the join run in, with forward slashes on
    /// every OS, so the facts of one OS name a file the way another OS's do.
    /// </summary>
    /// <param name="path">The full path.</param>
    /// <returns>The relative path.</returns>
    internal static string RelativePath(string path) => Path.GetRelativePath(Environment.CurrentDirectory, path).Replace('\\', '/');

    /// <summary>Reads a facts file; a line with the wrong number of fields (a file an older scan wrote) is an error.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The facts.</returns>
    /// <exception cref="InvalidDataException">The file is not a facts file of this scan.</exception>
    internal static FactFile Read(string path)
    {
        string assembly = string.Empty, rid = string.Empty, status = string.Empty;
        var sources = new List<(string, string)>();
        var traces = new ServiceTraces();
        foreach (string[] f in File.ReadLines(path).Where(line => line.Length > 0).Select(line => line.Split(Tab)))
        {
            if (!FieldCounts.TryGetValue(f[0], out int count) || f.Length != count)
            {
                throw new InvalidDataException($"{path}: a '{f[0]}' line with {f.Length} fields");
            }

            switch (f[0])
            {
                case "#assembly": assembly = f[1]; break;
                case "#rid": rid = f[1]; break;
                case "#status": status = f[1]; break;
                case "#source": sources.Add((f[1], f[2])); break;
                case "type": traces.Types.Add(new TypeTrace(f[1], f[2], f[3], f[4], f[5], IsText(f[6], "-") ? null : f[6], f[7], f[8], f[9], IsText(f[10], "-") ? null : f[10])); break;
                case "field": traces.Fields.Add(new FieldTrace(f[1], f[2], IsText(f[3], "1"), IsText(f[4], "1"), IsText(f[5], "1"), f[6], f[7], f[8], f[9], f[10], f[11], f[12])); break;
                case "use": traces.Uses.Add(new UseTrace(f[1], f[2], f[3], f[4], IsText(f[5], "1"), f[6])); break;
                case "lookup": traces.Lookups.Add(new LookupTrace(f[1], f[2], f[3], IsText(f[4], "1"), IsText(f[5], "1"), f[6])); break;
                case "new": traces.News.Add(new NewTrace(f[1], f[2], f[3], f[4])); break;
                case "registration": traces.Registrations.Add(new RegistrationTrace(f[1], f[2], f[3], f[4], f[5])); break;
                case "library": traces.Libraries.Add(new LibraryTrace(f[1], f[2], f[3], f[4], f[5], f[6])); break;
                default: throw new InvalidDataException($"{path}: a line of unknown kind '{f[0]}'");
            }
        }

        if (string.Equals(status, Scanned, StringComparison.Ordinal))
        {
            traces.Scanned.Add(assembly);
        }

        return new FactFile(assembly, rid, status, sources, traces);
    }

    /// <summary>Gets the file's text, its trace lines sorted so the same facts always give the same text.</summary>
    /// <returns>The text.</returns>
    internal string Text()
    {
        var header = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"#assembly\t{Assembly}\n#rid\t{Rid}\n#status\t{Clean(Status)}\n");
        foreach ((string path, string hash) in Sources.OrderBy(source => source.Path, StringComparer.Ordinal))
        {
            header.Append(CultureInfo.InvariantCulture, $"#source\t{path}\t{hash}\n");
        }

        IEnumerable<string[]> lines = Traces.Types.Select(t => new[] { "type", t.Assembly, t.Name, t.Namespace, t.Kind, t.Site, t.Base ?? "-", t.Derives, t.Implements, t.Attributes, t.HandleBase ?? "-" })
            .Concat(Traces.Fields.Select(t => new[] { "field", t.Owner, t.Name, Flag(t.IsStatic), Flag(t.IsStaticMutable), Flag(t.IsCaptured), t.Parts, t.Category, t.Native, t.Denice, t.DeniceTypes, t.Releasable, t.Site }))
            .Concat(Traces.Uses.Select(t => new[] { "use", t.Owner, t.Member, t.Kind, t.Target, Flag(t.InRegister), t.Site }))
            .Concat(Traces.Lookups.Select(t => new[] { "lookup", t.Owner, t.Member, t.Requested, Flag(t.IsAll), Flag(t.InRegister), t.Site }))
            .Concat(Traces.News.Select(t => new[] { "new", t.Owner, t.Member, t.Made, t.Site }))
            .Concat(Traces.Registrations.Select(t => new[] { "registration", t.Form, t.Shape, t.Located, t.Class, t.Site }))
            .Concat(Traces.Libraries.Select(t => new[] { "library", t.Type, t.Package, t.Kind, t.Disposability, t.Boundary, t.Read }));
        return header + string.Concat(lines.Select(fields => string.Join(Tab, fields.Select(Clean)) + "\n").Order(StringComparer.Ordinal));
    }

    private static bool IsText(string field, string text) => string.Equals(field, text, StringComparison.Ordinal);

    private static string Flag(bool value) => value ? "1" : "0";

    // A field never holds a tab or a line break, which would split it.
    private static string Clean(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
