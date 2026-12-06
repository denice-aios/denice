// Copyright (c) Denice.ai. All rights reserved.

// Denice build-output fingerprint: a single-file C# program (no SLN/csproj, like generate-dev-keys.cs), run by
// .github/actions/build-fingerprint via `dotnet run eng/fingerprint/fingerprint.cs -- <command> ...`.
//
// Purpose (Tim, 2026-11-30): "detect if there is nothing but a version change coming out of the .NET build, because
// that will affect test reruns". manifest and compare are report only; test-outputs is what CI reuses test results
// by (layer 4 of #83).
//
//   manifest <repoRoot> <out.json> [key=value ...]
//       Finds every project (*.csproj) that has build output under its bin/ folder and writes a JSON manifest of every
//       file in each output folder: a RAW SHA-256 for every file and, for every managed assembly, also a NORMALIZED
//       SHA-256 plus one hash per normalization of the values it blanked (so a comparison can name what differed).
//       The key=value pairs (rid, run, ref, commit, version, ...) are recorded as the manifest's context.
//   test-outputs <manifest.json>
//       Writes JSON {test project: hash of its build output} for the CI test-result proof keys (layer 4 of #83,
//       .github/actions/ci-test-reuse): every file under the project's bin/ folder by normalized hash where it has one,
//       by raw hash otherwise, symbol files (*.pdb) left out.
//   compare <current.json> [baseline.json]
//       Writes a Markdown report to stdout: per assembly "identical", "version/signature-only" or "real change", and per
//       test project whether its own assembly and every Denice assembly it references (transitively) are identical
//       after normalization ("test results would be reusable"). Without a baseline it says there is nothing to compare.
//
// The normalized hash is taken over a canonical walk of the assembly, not over its bytes: a version string that grows by
// one digit moves every later offset in the #Blob heap and the file, so blanking bytes in place cannot work. The walk
// covers the PE/COFF and CLI header fields that matter, every metadata table row with each heap reference replaced by
// the value it points to (so offsets drop out), every IL method body, mapped field data, managed resources, the #US
// heap and the Win32 resources. It leaves out ONLY these values, each hashed on its own as a "normalization":
//   assembly-version         Assembly table version, and an [AssemblyVersion] attribute value if one is emitted
//   file-version             the [AssemblyFileVersion] attribute value
//   informational-version    the [AssemblyInformationalVersion] attribute value
//   assemblyref-versions     the version of every reference to a Denice assembly (AssemblyRef rows, and the
//                            Version= of Denice assembly-qualified type names inside custom attribute values)
//   mvid                     the module version id
//   pe-timestamp             the COFF header time stamp (a content hash in a deterministic build)
//   pe-checksum              the optional header checksum
//   debug-directory          the debug directory entries and their data (PDB id, PDB checksum, ...)
//   strong-name-signature    the strong-name signature blob
//   authenticode             the certificate table (Authenticode signature)
//   win32-version-resource   the Win32 VERSIONINFO resource (file and product version strings)
//   strong-name-key          the public key / public key tokens of Denice assemblies and the strong-name-signed flag:
//                            pull request builds are not strong-name signed and branch pushes are, so without this
//                            every PR-to-branch comparison would be a "real change"
//   deps-versions            in a *.deps.json, the version of every project library (the Denice projects): its
//                            Name/Version keys, its version as a dependency, its runtime files' assembly and file versions
//   deps-package-hashes      in a *.deps.json, each package library's sha512: the hash of the .nupkg archive, not of what
//                            the build copied out of it (those files are fingerprinted themselves). The patched CefGlue
//                            package is rebuilt on Windows in every run (eng/cefglue/test-ensure.sh) and its zip carries
//                            timestamps, so its sha512 changed every run there (CI 46716141871 vs 46712142928, win-x64)
// A native .exe (the apphost) is normalized too: its PE/COFF fields, its Win32 resources (the version resource blanked)
// and every other section's content. Every other file (and an assembly the walk cannot read, which then carries an
// error) is compared by raw hash only.

// Its own gate (eng/fingerprint/Directory.Build.props keeps the product's analyzers and version stamp off this tool):
// warnings are errors and the latest .NET analyzers run. Never published, so no native AOT, which would also pull the
// ILCompiler package into every run.
#:property TreatWarningsAsErrors=true
#:property AnalysisLevel=latest-recommended
#:property PublishAot=false

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

return args switch
{
    ["manifest", string root, string output, .. string[] context] => ManifestCommand.Run(root, output, context),
    ["compare", string current] => CompareCommand.Run(current, baselinePath: null),
    ["compare", string current, string baseline] => CompareCommand.Run(current, baseline),
    ["test-outputs", string manifest] => TestOutputsCommand.Run(manifest),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: fingerprint.cs manifest <repoRoot> <out.json> [key=value ...]");
    Console.Error.WriteLine("       fingerprint.cs compare <current.json> [baseline.json]");
    Console.Error.WriteLine("       fingerprint.cs test-outputs <manifest.json>");
    return 2;
}

/// <summary>The manifest of one build's output.</summary>
internal sealed record BuildManifest(
    int Schema,
    IReadOnlyDictionary<string, string> Context,
    IReadOnlyList<ProjectOutput> Projects,
    IReadOnlyDictionary<string, FileFingerprint> Files);

/// <summary>One project's output folder and main assembly (paths relative to the repo root, '/' separated).</summary>
internal sealed record ProjectOutput(string Project, string Directory, string Assembly, bool Test);

/// <summary>One file's fingerprint; the optional members are set for managed assemblies only.</summary>
internal sealed record FileFingerprint(
    string Raw,
    string? Normalized = null,
    string? Assembly = null,
    IReadOnlyList<string>? References = null,
    IReadOnlyDictionary<string, string>? Normalizations = null,
    string? Error = null);

/// <summary>Source-generated JSON for the manifest (a file-based program is trimmed, so no reflection serializer).</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BuildManifest))]
[JsonSerializable(typeof(SortedDictionary<string, string>))]
internal sealed partial class ManifestJson : JsonSerializerContext;

/// <summary>Writes a build's manifest.</summary>
internal static class ManifestCommand
{
    /// <summary>
    /// The manifest schema. Raise it whenever a hash changes meaning (what the walk keeps or blanks), so a comparison
    /// with a manifest written by another version of this tool is refused instead of reported as "real change".
    /// 2: signatures are blanked whether or not they are present. 3: deps.json and apphosts are normalized. 4: package
    /// hashes in deps.json are blanked.
    /// </summary>
    public const int Schema = 4;

    public static int Run(string root, string output, string[] context)
    {
        string fullRoot = Path.GetFullPath(root);
        List<ProjectOutput> projects = ProjectDiscovery.Find(fullRoot);
        var own = projects.Select(p => p.Project).ToHashSet(StringComparer.Ordinal);
        var files = new ConcurrentDictionary<string, FileFingerprint>(StringComparer.Ordinal);
        IEnumerable<string> paths = projects
            .Select(p => p.Directory)
            .Distinct(StringComparer.Ordinal)
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(fullRoot, d), "*", SearchOption.AllDirectories));
        Parallel.ForEach(paths, path => files[Paths.Relative(fullRoot, path)] = FileHasher.Fingerprint(path, own));

        var manifest = new BuildManifest(
            Schema,
            ParseContext(context),
            projects,
            new SortedDictionary<string, FileFingerprint>(files, StringComparer.Ordinal));
        string fullOutput = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput)!);
        File.WriteAllText(fullOutput, JsonSerializer.Serialize(manifest, ManifestJson.Default.BuildManifest));

        int assemblies = files.Values.Count(f => f.Assembly is not null);
        int errors = files.Values.Count(f => f.Error is not null);
        Console.WriteLine(
            $"wrote {fullOutput}: {projects.Count} project outputs, {files.Count} files, {assemblies} normalized assemblies, {errors} not normalizable");
        return 0;
    }

    private static SortedDictionary<string, string> ParseContext(string[] pairs)
    {
        var context = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in pairs)
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new ArgumentException($"context must be key=value, got '{pair}'", nameof(pairs));
            }

            context[pair[..equals]] = pair[(equals + 1)..];
        }

        return context;
    }
}

/// <summary>Finds each project's build output: the folders under its bin/ that hold its main assembly.</summary>
internal static class ProjectDiscovery
{
    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", "target"];

    public static List<ProjectOutput> Find(string root)
    {
        var outputs = new List<ProjectOutput>();
        foreach (string project in EnumerateProjects(root))
        {
            string name = Path.GetFileNameWithoutExtension(project);
            string bin = Path.Combine(Path.GetDirectoryName(project)!, "bin");
            if (!Directory.Exists(bin))
            {
                continue;
            }

            bool test = File.ReadAllText(project).Contains("Microsoft.NET.Test.Sdk", StringComparison.Ordinal);
            foreach (string assembly in Directory.EnumerateFiles(bin, name + ".dll", SearchOption.AllDirectories))
            {
                outputs.Add(new ProjectOutput(
                    name,
                    Paths.Relative(root, Path.GetDirectoryName(assembly)!),
                    Paths.Relative(root, assembly),
                    test));
            }
        }

        return [.. outputs.OrderBy(o => o.Assembly, StringComparer.Ordinal)];
    }

    private static IEnumerable<string> EnumerateProjects(string folder)
    {
        foreach (string project in Directory.EnumerateFiles(folder, "*.csproj"))
        {
            yield return project;
        }

        foreach (string child in Directory.EnumerateDirectories(folder))
        {
            string name = Path.GetFileName(child);
            if (name.StartsWith('.') || SkippedFolders.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            foreach (string project in EnumerateProjects(child))
            {
                yield return project;
            }
        }
    }
}

/// <summary>Repo-relative, '/'-separated paths, the same on every OS.</summary>
internal static class Paths
{
    public static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');
}

/// <summary>SHA-256 as lowercase hex.</summary>
internal static class Sha
{
    public static string Of(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string OfFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}

/// <summary>Fingerprints one file: raw hash always, normalized hash for a managed assembly.</summary>
internal static class FileHasher
{
    public static FileFingerprint Fingerprint(string path, IReadOnlySet<string> own)
    {
        string extension = Path.GetExtension(path);
        if (path.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
        {
            byte[] deps = File.ReadAllBytes(path);
            return DepsNormalizer.Fingerprint(deps, Sha.Of(deps));
        }

        if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new FileFingerprint(Sha.OfFile(path));
        }

        byte[] bytes = File.ReadAllBytes(path);
        string raw = Sha.Of(bytes);
        try
        {
            return AssemblyNormalizer.Fingerprint(
                bytes, raw, own, isExecutable: extension.Equals(".exe", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException
                                     or NotSupportedException or ArgumentOutOfRangeException)
        {
            // Not readable as a PE/managed image (or a shape the walk does not know): compared by raw hash only, and
            // the reason is kept so the report can show it.
            return new FileFingerprint(raw, Error: $"{e.GetType().Name}: {e.Message}");
        }
    }
}

/// <summary>
/// The canonical form being hashed: <see cref="Keep(ReadOnlySpan{byte})"/> adds content to the normalized hash;
/// <see cref="Blank(string, ReadOnlySpan{byte})"/> leaves a fixed marker there instead and adds the value to that
/// normalization's own hash.
/// </summary>
internal sealed class CanonicalHash : IDisposable
{
    private readonly IncrementalHash normalized = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly SortedDictionary<string, IncrementalHash> blanked = new(StringComparer.Ordinal);

    public void Keep(ReadOnlySpan<byte> data) => Append(normalized, data);

    public void Keep(long value) => Append(normalized, value);

    public void Keep(string text) => Keep(Encoding.UTF8.GetBytes(text));

    public void Blank(string normalization, ReadOnlySpan<byte> data)
    {
        Keep(normalization);
        Append(Part(normalization), data);
    }

    public void Blank(string normalization, long value)
    {
        Keep(normalization);
        Append(Part(normalization), value);
    }

    public void Blank(string normalization, string text) => Blank(normalization, Encoding.UTF8.GetBytes(text));

    public string Normalized() => Convert.ToHexStringLower(normalized.GetCurrentHash());

    public SortedDictionary<string, string> Normalizations() =>
        new(
            blanked.ToDictionary(p => p.Key, p => Convert.ToHexStringLower(p.Value.GetCurrentHash()), StringComparer.Ordinal),
            StringComparer.Ordinal);

    public void Dispose()
    {
        normalized.Dispose();
        foreach (IncrementalHash hash in blanked.Values)
        {
            hash.Dispose();
        }
    }

    private static void Append(IncrementalHash hash, ReadOnlySpan<byte> data)
    {
        Append(hash, data.Length);
        hash.AppendData(data);
    }

    private static void Append(IncrementalHash hash, long value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private IncrementalHash Part(string normalization)
    {
        if (!blanked.TryGetValue(normalization, out IncrementalHash? hash))
        {
            hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            blanked[normalization] = hash;
        }

        return hash;
    }
}

/// <summary>The normalizations (see the file header for what each one blanks).</summary>
internal static class Normalization
{
    public const string AssemblyVersion = "assembly-version";
    public const string FileVersion = "file-version";
    public const string InformationalVersion = "informational-version";
    public const string AssemblyRefVersions = "assemblyref-versions";
    public const string Mvid = "mvid";
    public const string PeTimestamp = "pe-timestamp";
    public const string PeChecksum = "pe-checksum";
    public const string DebugDirectory = "debug-directory";
    public const string StrongNameSignature = "strong-name-signature";
    public const string Authenticode = "authenticode";
    public const string Win32VersionResource = "win32-version-resource";
    public const string StrongNameKey = "strong-name-key";
    public const string DepsVersions = "deps-versions";
    public const string DepsPackageHashes = "deps-package-hashes";
}

/// <summary>Canonicalizes one managed assembly (PE headers, Win32 resources, then the metadata walk).</summary>
internal static class AssemblyNormalizer
{
    private const int ResourceTypeVersion = 16;

    public static FileFingerprint Fingerprint(byte[] bytes, string raw, IReadOnlySet<string> own, bool isExecutable)
    {
        using var pe = new PEReader(ImmutableArray.Create(bytes));
        if (!pe.HasMetadata)
        {
            // A native .exe beside a managed assembly is its apphost: the SDK's template plus that assembly's Win32
            // resources (the version). Any other native file compares raw.
            return isExecutable ? NativeExecutableNormalizer.Fingerprint(pe, bytes, raw) : new FileFingerprint(raw);
        }

        MetadataReader md = pe.GetMetadataReader();
        using var canon = new CanonicalHash();
        CanonicalizeHeaders(pe, bytes, canon);
        CanonicalizeWin32Resources(pe, canon);
        new MetadataWalk(pe, md, own, canon).Run();

        string? name = md.IsAssembly ? md.GetString(md.GetAssemblyDefinition().Name) : null;
        List<string> references = [.. md.AssemblyReferences
            .Select(h => md.GetString(md.GetAssemblyReference(h).Name))
            .Where(own.Contains)
            .Order(StringComparer.Ordinal)];
        return new FileFingerprint(raw, canon.Normalized(), name, references, canon.Normalizations());
    }

    private static void CanonicalizeHeaders(PEReader pe, byte[] bytes, CanonicalHash canon)
    {
        CanonicalizePeHeaders(pe, bytes, canon);
        CanonicalizeCliHeader(pe, bytes, canon);
    }

    /// <summary>The PE/COFF fields every image has (managed or native).</summary>
    internal static void CanonicalizePeHeaders(PEReader pe, byte[] bytes, CanonicalHash canon)
    {
        PEHeaders headers = pe.PEHeaders;
        CoffHeader coff = headers.CoffHeader;
        canon.Keep((long)coff.Machine);
        canon.Keep((long)coff.Characteristics);
        canon.Blank(Normalization.PeTimestamp, coff.TimeDateStamp);

        PEHeader optional = headers.PEHeader ?? throw new BadImageFormatException("no PE optional header");
        canon.Keep((long)optional.Magic);
        canon.Keep((long)optional.Subsystem);
        canon.Keep((long)optional.DllCharacteristics);
        canon.Blank(Normalization.PeChecksum, optional.CheckSum);

        // A signature is blanked whether or not it is present: Blank also writes the normalization's name into the
        // normalized hash, so blanking only a present one made every signed-vs-unsigned build (a PR or merge-queue build
        // against a branch push) a "real change".
        // The certificate table's "RVA" is a file offset (PE/COFF spec, "The Attribute Certificate Table").
        DirectoryEntry certificates = optional.CertificateTableDirectory;
        canon.Blank(
            Normalization.Authenticode,
            certificates.Size > 0 ? bytes.AsSpan(certificates.RelativeVirtualAddress, certificates.Size) : []);

        foreach (DebugDirectoryEntry entry in pe.ReadDebugDirectory())
        {
            canon.Blank(Normalization.DebugDirectory, (long)entry.Type);
            canon.Blank(Normalization.DebugDirectory, bytes.AsSpan(entry.DataPointer, entry.DataSize));
        }
    }

    private static void CanonicalizeCliHeader(PEReader pe, byte[] bytes, CanonicalHash canon)
    {
        CorHeader cor = pe.PEHeaders.CorHeader ?? throw new BadImageFormatException("no CLI header");
        canon.Keep((long)(cor.Flags & ~CorFlags.StrongNameSigned));
        canon.Blank(Normalization.StrongNameKey, (long)(cor.Flags & CorFlags.StrongNameSigned));
        canon.Keep(cor.EntryPointTokenOrRelativeVirtualAddress);
        DirectoryEntry signature = cor.StrongNameSignatureDirectory;
        canon.Blank(
            Normalization.StrongNameSignature,
            signature.Size > 0 ? Section(pe, signature.RelativeVirtualAddress, signature.Size).AsSpan() : []);

        if (cor.ManagedNativeHeaderDirectory.Size > 0)
        {
            // Precompiled (ReadyToRun) native code cannot be walked: keep the whole image, so it compares raw.
            canon.Keep(bytes);
        }
    }

    internal static void CanonicalizeWin32Resources(PEReader pe, CanonicalHash canon)
    {
        DirectoryEntry resources = pe.PEHeaders.PEHeader!.ResourceTableDirectory;
        if (resources.Size == 0)
        {
            return;
        }

        ImmutableArray<byte> section = pe.GetSectionData(resources.RelativeVirtualAddress).GetContent();
        WalkResourceDirectory(pe, section.AsSpan(), offset: 0, depth: 0, type: -1, canon);
    }

    // IMAGE_RESOURCE_DIRECTORY: 16-byte header (named and id entry counts at 12 and 14), then 8-byte entries; a set high
    // bit marks a subdirectory (or a named entry). Levels: type, name, language. Leaves are IMAGE_RESOURCE_DATA_ENTRY.
    private static void WalkResourceDirectory(
        PEReader pe, ReadOnlySpan<byte> section, int offset, int depth, int type, CanonicalHash canon)
    {
        const uint HighBit = 0x8000_0000;
        int entries = Le.U16(section, offset + 12) + Le.U16(section, offset + 14);
        for (int i = 0; i < entries; i++)
        {
            int entry = offset + 16 + (i * 8);
            uint nameOrId = Le.U32(section, entry);
            uint target = Le.U32(section, entry + 4);
            bool named = (nameOrId & HighBit) != 0;
            int entryType = depth == 0 ? (named ? -1 : (int)nameOrId) : type;
            canon.Keep(named ? ResourceName(section, (int)(nameOrId & ~HighBit)) : nameOrId.ToString(CultureInfo.InvariantCulture));
            if ((target & HighBit) != 0)
            {
                WalkResourceDirectory(pe, section, (int)(target & ~HighBit), depth + 1, entryType, canon);
                continue;
            }

            int dataRva = (int)Le.U32(section, (int)target);
            int size = (int)Le.U32(section, (int)target + 4);
            ImmutableArray<byte> data = Section(pe, dataRva, size);
            if (entryType == ResourceTypeVersion)
            {
                canon.Blank(Normalization.Win32VersionResource, data.AsSpan());
            }
            else
            {
                canon.Keep(data.AsSpan());
            }
        }
    }

    private static string ResourceName(ReadOnlySpan<byte> section, int offset) =>
        Encoding.Unicode.GetString(section.Slice(offset + 2, Le.U16(section, offset) * 2));

    internal static ImmutableArray<byte> Section(PEReader pe, int rva, int size) =>
        pe.GetSectionData(rva).GetContent(0, size);
}

/// <summary>Little-endian reads.</summary>
internal static class Le
{
    public static int U16(ReadOnlySpan<byte> data, int offset) =>
        System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

    public static uint U32(ReadOnlySpan<byte> data, int offset) =>
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}

/// <summary>
/// Canonicalizes a native executable (the apphost): the PE/COFF fields, the Win32 resources with the version resource
/// blanked, and every other section's content by name. Section placement is left out: a version resource that grows
/// moves the sections after .rsrc without changing what they hold.
/// </summary>
internal static class NativeExecutableNormalizer
{
    private const string ResourceSection = ".rsrc";

    public static FileFingerprint Fingerprint(PEReader pe, byte[] bytes, string raw)
    {
        using var canon = new CanonicalHash();
        AssemblyNormalizer.CanonicalizePeHeaders(pe, bytes, canon);
        AssemblyNormalizer.CanonicalizeWin32Resources(pe, canon);
        foreach (SectionHeader section in pe.PEHeaders.SectionHeaders)
        {
            if (string.Equals(section.Name, ResourceSection, StringComparison.Ordinal))
            {
                continue;
            }

            canon.Keep(section.Name);
            canon.Keep(bytes.AsSpan(section.PointerToRawData, section.SizeOfRawData));
        }

        return new FileFingerprint(raw, canon.Normalized(), Normalizations: canon.Normalizations());
    }
}

/// <summary>
/// Canonicalizes a <c>*.deps.json</c>: every value in document order, with the version of each project library (the
/// Denice projects, <c>"type": "project"</c>) blanked wherever it appears: in its <c>Name/Version</c> keys, as a
/// dependency's version, and as the assembly and file versions of its runtime files; and with each library's
/// <c>sha512</c> (the package archive's hash) blanked.
/// </summary>
internal static class DepsNormalizer
{
    private const string PackageHash = "sha512";
    private static readonly string[] ProjectFileVersions = ["assemblyVersion", "fileVersion"];

    public static FileFingerprint Fingerprint(byte[] bytes, string raw)
    {
        JsonNode root = JsonNode.Parse(bytes) ?? throw new InvalidDataException("a deps.json holds no document");
        var projects = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root["libraries"] is JsonObject libraries)
        {
            foreach ((string key, JsonNode? library) in libraries)
            {
                int slash = key.LastIndexOf('/');
                if (slash > 0 && string.Equals(library?["type"]?.GetValue<string>(), "project", StringComparison.Ordinal))
                {
                    projects[key[..slash]] = key[(slash + 1)..];
                }
            }
        }

        using var canon = new CanonicalHash();
        Walk(root, name: null, inProject: false, projects, canon);
        return new FileFingerprint(raw, canon.Normalized(), Normalizations: canon.Normalizations());
    }

    private static void Walk(
        JsonNode? node, string? name, bool inProject, Dictionary<string, string> projects, CanonicalHash canon)
    {
        switch (node)
        {
            case JsonObject obj:
                canon.Keep("{");
                foreach ((string key, JsonNode? child) in obj)
                {
                    int slash = key.LastIndexOf('/');
                    bool project = slash > 0
                                   && projects.TryGetValue(key[..slash], out string? version)
                                   && string.Equals(version, key[(slash + 1)..], StringComparison.Ordinal);
                    if (project)
                    {
                        canon.Keep(key[..(slash + 1)]);
                        canon.Blank(Normalization.DepsVersions, key[(slash + 1)..]);
                    }
                    else
                    {
                        canon.Keep(key);
                    }

                    Walk(child, key, inProject || project, projects, canon);
                }

                canon.Keep("}");
                break;
            case JsonArray array:
                canon.Keep("[");
                foreach (JsonNode? child in array)
                {
                    Walk(child, name: null, inProject, projects, canon);
                }

                canon.Keep("]");
                break;
            case null:
                canon.Keep("null");
                break;
            default:
                string text = node.ToJsonString();
                bool dependencyVersion = name is not null
                                         && projects.TryGetValue(name, out string? expected)
                                         && node is JsonValue value
                                         && value.TryGetValue(out string? actual)
                                         && string.Equals(actual, expected, StringComparison.Ordinal);
                bool fileVersion = inProject && name is not null && ProjectFileVersions.Contains(name, StringComparer.Ordinal);
                if (dependencyVersion || fileVersion)
                {
                    canon.Blank(Normalization.DepsVersions, text);
                }
                else if (string.Equals(name, PackageHash, StringComparison.Ordinal))
                {
                    canon.Blank(Normalization.DepsPackageHashes, text);
                }
                else
                {
                    canon.Keep(text);
                }

                break;
        }
    }
}

/// <summary>
/// Writes, per test project, the hash of everything its run loads from its build output (layer 4 of #83): every file
/// under the project's bin/ folder by its normalized hash where it has one (assemblies, apphosts, deps.json) and by its
/// raw hash otherwise. Symbol files (*.pdb) are left out: they follow their assembly, and carry the source line numbers a
/// comment-only change moves. The CI proof key of a test project's results is built on this
/// (.github/actions/ci-test-reuse).
/// </summary>
internal static class TestOutputsCommand
{
    private const string Bin = "/bin/";

    public static int Run(string manifestPath)
    {
        BuildManifest manifest = CompareCommand.Load(manifestPath);
        var outputs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (ProjectOutput project in manifest.Projects.Where(p => p.Test))
        {
            int bin = project.Directory.IndexOf(Bin, StringComparison.Ordinal);
            if (bin < 0)
            {
                throw new InvalidDataException($"{project.Directory}: not under a bin/ folder");
            }

            string prefix = project.Directory[..(bin + Bin.Length)];
            var hash = new StringBuilder();
            foreach ((string path, FileFingerprint file) in manifest.Files
                         .Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal)
                                     && !f.Key.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                hash.Append(path[prefix.Length..]).Append('\0').Append(file.Normalized ?? file.Raw).Append('\n');
            }

            string value = Sha.Of(Encoding.UTF8.GetBytes(hash.ToString()));
            if (outputs.TryGetValue(project.Project, out string? other) && !string.Equals(other, value, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"{project.Project}: two different bin/ folders");
            }

            outputs[project.Project] = value;
        }

        Console.WriteLine(JsonSerializer.Serialize(outputs, ManifestJson.Default.SortedDictionaryStringString));
        return 0;
    }
}

/// <summary>
/// Walks every metadata table row (ECMA-335 II.22) with heap references replaced by their values, so that a version
/// string changing length (which moves every later #Blob offset) does not change the canonical form.
/// </summary>
internal sealed class MetadataWalk(PEReader pe, MetadataReader md, IReadOnlySet<string> own, CanonicalHash canon)
{
    private const string InternalsVisibleTo = "System.Runtime.CompilerServices.InternalsVisibleToAttribute";

    private static readonly Dictionary<string, string> VersionAttributes = new(StringComparer.Ordinal)
    {
        ["System.Reflection.AssemblyVersionAttribute"] = Normalization.AssemblyVersion,
        ["System.Reflection.AssemblyFileVersionAttribute"] = Normalization.FileVersion,
        ["System.Reflection.AssemblyInformationalVersionAttribute"] = Normalization.InformationalVersion,
    };

    private readonly ImmutableArray<byte> metadata = pe.GetMetadata().GetContent();
    private HashSet<string>? ownTypes;

    public void Run()
    {
        byte heapSizes = metadata[TablesStreamOffset() + 6];
        var layout = new TableLayout(md, heapSizes);
        ReadOnlySpan<byte> bytes = metadata.AsSpan();
        for (int t = 0; t < MetadataTokens.TableCount; t++)
        {
            var table = (TableIndex)t;
            int rows = md.GetTableRowCount(table);
            if (rows == 0)
            {
                continue;
            }

            Column[] columns = layout.Columns(table);
            int start = md.GetTableMetadataOffset(table);
            int rowSize = md.GetTableRowSize(table);
            canon.Keep(t);
            canon.Keep(rows);
            uint[] values = new uint[columns.Length];
            for (int row = 1; row <= rows; row++)
            {
                int offset = start + ((row - 1) * rowSize);
                for (int c = 0; c < columns.Length; c++)
                {
                    values[c] = columns[c].Size == 2 ? (uint)Le.U16(bytes, offset) : Le.U32(bytes, offset);
                    offset += columns[c].Size;
                }

                EmitRow(table, row, columns, values);
            }
        }

        int userStrings = md.GetHeapMetadataOffset(HeapIndex.UserString);
        canon.Keep(bytes.Slice(userStrings, md.GetHeapSize(HeapIndex.UserString)));
    }

    private void EmitRow(TableIndex table, int row, Column[] columns, uint[] values)
    {
        bool ownReference = table == TableIndex.AssemblyRef && own.Contains(String(values[6]));
        for (int c = 0; c < columns.Length; c++)
        {
            uint v = values[c];
            switch (table, c)
            {
                case (TableIndex.Module, 2):
                    canon.Blank(Normalization.Mvid, md.GetGuid(MetadataTokens.GuidHandle((int)v)).ToByteArray());
                    break;
                case (TableIndex.MethodDef, 0):
                    EmitMethodBody((int)v);
                    break;
                case (TableIndex.FieldRva, 0):
                    EmitFieldData((int)v, (int)values[1]);
                    break;
                case (TableIndex.Assembly, >= 1 and <= 4):
                    canon.Blank(Normalization.AssemblyVersion, v);
                    break;
                case (TableIndex.Assembly, 5):
                    canon.Keep(v & ~(uint)System.Reflection.AssemblyFlags.PublicKey);
                    canon.Blank(Normalization.StrongNameKey, v & (uint)System.Reflection.AssemblyFlags.PublicKey);
                    break;
                case (TableIndex.Assembly, 6):
                    canon.Blank(Normalization.StrongNameKey, Blob(v));
                    break;
                case (TableIndex.AssemblyRef, <= 3) when ownReference:
                    canon.Blank(Normalization.AssemblyRefVersions, v);
                    break;
                case (TableIndex.AssemblyRef, 5) when ownReference:
                    canon.Blank(Normalization.StrongNameKey, Blob(v));
                    break;
                case (TableIndex.CustomAttribute, 2):
                    EmitCustomAttributeValue(row, Blob(v));
                    break;
                case (TableIndex.ManifestResource, 0) when values[3] == 0:
                    EmitManagedResource((int)v);
                    break;
                default:
                    EmitColumn(columns[c].Kind, v);
                    break;
            }
        }
    }

    private void EmitColumn(ColumnKind kind, uint v)
    {
        switch (kind)
        {
            case ColumnKind.String:
                canon.Keep(String(v));
                break;
            case ColumnKind.Guid:
                canon.Keep(v == 0 ? [] : md.GetGuid(MetadataTokens.GuidHandle((int)v)).ToByteArray());
                break;
            case ColumnKind.Blob:
                canon.Keep(Blob(v));
                break;
            default:
                canon.Keep(v);
                break;
        }
    }

    private void EmitMethodBody(int rva)
    {
        canon.Keep(rva == 0 ? 0 : 1);
        if (rva == 0)
        {
            return;
        }

        MethodBodyBlock body = pe.GetMethodBody(rva);
        canon.Keep(body.MaxStack);
        canon.Keep(body.LocalVariablesInitialized ? 1 : 0);
        canon.Keep(body.LocalSignature.IsNil ? 0 : MetadataTokens.GetToken(body.LocalSignature));
        canon.Keep(body.GetILBytes());
        foreach (ExceptionRegion region in body.ExceptionRegions)
        {
            canon.Keep((long)region.Kind);
            canon.Keep(region.TryOffset);
            canon.Keep(region.TryLength);
            canon.Keep(region.HandlerOffset);
            canon.Keep(region.HandlerLength);
            canon.Keep(region.FilterOffset);
            canon.Keep(region.CatchType.IsNil ? 0 : MetadataTokens.GetToken(region.CatchType));
        }
    }

    // Mapped field data (array/span initializers) has no length of its own: it is the size of the field's type.
    private void EmitFieldData(int rva, int fieldRow)
    {
        FieldDefinition field = md.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle(fieldRow));
        BlobReader signature = md.GetBlobReader(field.Signature);
        _ = signature.ReadSignatureHeader();
        SignatureTypeCode code = signature.ReadSignatureTypeCode();
        while (code is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
        {
            _ = signature.ReadTypeHandle();
            code = signature.ReadSignatureTypeCode();
        }

        int size = code switch
        {
            SignatureTypeCode.Boolean or SignatureTypeCode.SByte or SignatureTypeCode.Byte => 1,
            SignatureTypeCode.Char or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 => 2,
            SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Single => 4,
            SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 or SignatureTypeCode.Double => 8,
            SignatureTypeCode.TypeHandle => TypeSize(signature.ReadTypeHandle()),
            _ => throw new NotSupportedException($"mapped field data of signature type {code}"),
        };
        canon.Keep(AssemblyNormalizer.Section(pe, rva, size).AsSpan());
    }

    private int TypeSize(EntityHandle type)
    {
        int size = type.Kind == HandleKind.TypeDefinition
            ? md.GetTypeDefinition((TypeDefinitionHandle)type).GetLayout().Size
            : 0;
        return size > 0 ? size : throw new NotSupportedException("mapped field data of a type without an explicit size");
    }

    // An embedded managed resource: a 4-byte length then the data, at its offset into the CLI resources directory.
    private void EmitManagedResource(int offset)
    {
        int rva = pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + offset;
        BlobReader reader = pe.GetSectionData(rva).GetReader();
        int length = reader.ReadInt32();
        canon.Keep(reader.ReadBytes(length));
    }

    private void EmitCustomAttributeValue(int row, byte[] value)
    {
        CustomAttribute attribute = md.GetCustomAttribute(MetadataTokens.CustomAttributeHandle(row));
        string type = AttributeTypeName(attribute.Constructor);
        if (attribute.Parent.Kind == HandleKind.AssemblyDefinition
            && VersionAttributes.TryGetValue(type, out string? normalization))
        {
            canon.Blank(normalization, value);
        }
        else if (string.Equals(type, InternalsVisibleTo, StringComparison.Ordinal))
        {
            EmitInternalsVisibleTo(value);
        }
        else
        {
            ownTypes ??= OwnTypeReferences();
            canon.Keep(SerStrings.Normalize(value, ownTypes, own, canon));
        }
    }

    // [InternalsVisibleTo("Name, PublicKey=...")]: prolog (2 bytes), then the one string argument as a SerString.
    private void EmitInternalsVisibleTo(byte[] value)
    {
        (int size, int length) = SerStrings.ReadCompressed(value, 2);
        string friend = Encoding.UTF8.GetString(value, 2 + size, length);
        int key = friend.IndexOf(", PublicKey=", StringComparison.Ordinal);
        canon.Keep(key < 0 ? friend : friend[..key]);
        canon.Blank(Normalization.StrongNameKey, key < 0 ? string.Empty : friend[key..]);
        canon.Keep(value.AsSpan(2 + size + length));
    }

    // The full names ("Namespace.Type", nested "Namespace.Outer+Inner") of the types this assembly references from Denice
    // assemblies: where a Denice assembly-qualified type name may start inside a custom attribute value.
    private HashSet<string> OwnTypeReferences()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (TypeReferenceHandle handle in md.TypeReferences)
        {
            if (OwnTypeName(handle) is { } name)
            {
                _ = names.Add(name);
            }
        }

        return names;
    }

    private string? OwnTypeName(TypeReferenceHandle handle)
    {
        TypeReference reference = md.GetTypeReference(handle);
        string name = md.GetString(reference.Name);
        string ns = md.GetString(reference.Namespace);
        string local = ns.Length == 0 ? name : $"{ns}.{name}";
        return reference.ResolutionScope.Kind switch
        {
            HandleKind.AssemblyReference when own.Contains(
                md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name)) => local,
            HandleKind.TypeReference when OwnTypeName((TypeReferenceHandle)reference.ResolutionScope) is { } outer =>
                $"{outer}+{name}",
            _ => null,
        };
    }

    private string AttributeTypeName(EntityHandle constructor)
    {
        switch (constructor.Kind)
        {
            case HandleKind.MemberReference:
                EntityHandle parent = md.GetMemberReference((MemberReferenceHandle)constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference)
                {
                    return string.Empty;
                }

                TypeReference reference = md.GetTypeReference((TypeReferenceHandle)parent);
                return md.GetString(reference.Namespace) + "." + md.GetString(reference.Name);
            case HandleKind.MethodDefinition:
                TypeDefinition definition =
                    md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType());
                return md.GetString(definition.Namespace) + "." + md.GetString(definition.Name);
            default:
                return string.Empty;
        }
    }

    private string String(uint offset) => md.GetString(MetadataTokens.StringHandle((int)offset));

    private byte[] Blob(uint offset) => md.GetBlobBytes(MetadataTokens.BlobHandle((int)offset));

    // The metadata root (ECMA-335 II.24.2.1): signature, versions, reserved, version string length + string, flags,
    // stream count, then stream headers (offset, size, null-terminated name padded to 4). The tables stream is "#~"
    // (or "#-" uncompressed); its HeapSizes byte is at offset 6.
    private int TablesStreamOffset()
    {
        ReadOnlySpan<byte> bytes = metadata.AsSpan();
        int position = 16 + (int)Le.U32(bytes, 12);
        int streams = Le.U16(bytes, position + 2);
        position += 4;
        for (int s = 0; s < streams; s++)
        {
            int offset = (int)Le.U32(bytes, position);
            int nameStart = position + 8;
            int nameEnd = bytes[nameStart..].IndexOf((byte)0) + nameStart;
            string name = Encoding.ASCII.GetString(bytes[nameStart..nameEnd]);
            if (name is "#~" or "#-")
            {
                return offset;
            }

            position = (nameEnd + 4) & ~3;
        }

        throw new BadImageFormatException("no metadata tables stream");
    }
}

/// <summary>How a metadata table column is stored.</summary>
internal enum ColumnKind
{
    Constant,
    String,
    Guid,
    Blob,
    Index,
}

/// <summary>One column: how it is stored and its size in bytes in this image.</summary>
internal readonly record struct Column(ColumnKind Kind, int Size);

/// <summary>
/// The ECMA-335 II.22 table schema and the column sizes it implies for one image (heap index sizes from the HeapSizes
/// byte; table and coded index sizes from row counts). Every table's computed row size is checked against the row
/// size System.Reflection.Metadata reports, so a schema mistake fails loudly instead of misreading rows.
/// </summary>
internal sealed class TableLayout(MetadataReader md, byte heapSizes)
{
    // One line per table, in TableIndex order: u2/u4 constants, str/guid/blob heap indexes, a table name (simple
    // index) or a coded index name.
    private static readonly string[] Schema =
    [
        /* Module                 */ "u2 str guid guid guid",
        /* TypeRef                */ "ResolutionScope str str",
        /* TypeDef                */ "u4 str str TypeDefOrRef Field MethodDef",
        /* FieldPtr               */ "Field",
        /* Field                  */ "u2 str blob",
        /* MethodPtr              */ "MethodDef",
        /* MethodDef              */ "u4 u2 u2 str blob Param",
        /* ParamPtr               */ "Param",
        /* Param                  */ "u2 u2 str",
        /* InterfaceImpl          */ "TypeDef TypeDefOrRef",
        /* MemberRef              */ "MemberRefParent str blob",
        /* Constant               */ "u2 HasConstant blob",
        /* CustomAttribute        */ "HasCustomAttribute CustomAttributeType blob",
        /* FieldMarshal           */ "HasFieldMarshal blob",
        /* DeclSecurity           */ "u2 HasDeclSecurity blob",
        /* ClassLayout            */ "u2 u4 TypeDef",
        /* FieldLayout            */ "u4 Field",
        /* StandAloneSig          */ "blob",
        /* EventMap               */ "TypeDef Event",
        /* EventPtr               */ "Event",
        /* Event                  */ "u2 str TypeDefOrRef",
        /* PropertyMap            */ "TypeDef Property",
        /* PropertyPtr            */ "Property",
        /* Property               */ "u2 str blob",
        /* MethodSemantics        */ "u2 MethodDef HasSemantics",
        /* MethodImpl             */ "TypeDef MethodDefOrRef MethodDefOrRef",
        /* ModuleRef              */ "str",
        /* TypeSpec               */ "blob",
        /* ImplMap                */ "u2 MemberForwarded str ModuleRef",
        /* FieldRva               */ "u4 Field",
        /* EncLog                 */ "u4 u4",
        /* EncMap                 */ "u4",
        /* Assembly               */ "u4 u2 u2 u2 u2 u4 blob str str",
        /* AssemblyProcessor      */ "u4",
        /* AssemblyOS             */ "u4 u4 u4",
        /* AssemblyRef            */ "u2 u2 u2 u2 u4 blob str str blob",
        /* AssemblyRefProcessor   */ "u4 AssemblyRef",
        /* AssemblyRefOS          */ "u4 u4 u4 AssemblyRef",
        /* File                   */ "u4 str blob",
        /* ExportedType           */ "u4 u4 str str Implementation",
        /* ManifestResource       */ "u4 u4 str Implementation",
        /* NestedClass            */ "TypeDef TypeDef",
        /* GenericParam           */ "u2 u2 TypeOrMethodDef str",
        /* MethodSpec             */ "MethodDefOrRef blob",
        /* GenericParamConstraint */ "GenericParam TypeDefOrRef",
    ];

    // Coded indexes (ECMA-335 II.24.2.6): the tag bits and the tables whose row counts decide the size.
    private static readonly Dictionary<string, (int Bits, TableIndex[] Tables)> Coded = new(StringComparer.Ordinal)
    {
        ["TypeDefOrRef"] = (2, [TableIndex.TypeDef, TableIndex.TypeRef, TableIndex.TypeSpec]),
        ["HasConstant"] = (2, [TableIndex.Field, TableIndex.Param, TableIndex.Property]),
        ["HasCustomAttribute"] = (5, [
            TableIndex.MethodDef, TableIndex.Field, TableIndex.TypeRef, TableIndex.TypeDef, TableIndex.Param,
            TableIndex.InterfaceImpl, TableIndex.MemberRef, TableIndex.Module, TableIndex.DeclSecurity,
            TableIndex.Property, TableIndex.Event, TableIndex.StandAloneSig, TableIndex.ModuleRef, TableIndex.TypeSpec,
            TableIndex.Assembly, TableIndex.AssemblyRef, TableIndex.File, TableIndex.ExportedType,
            TableIndex.ManifestResource, TableIndex.GenericParam, TableIndex.GenericParamConstraint, TableIndex.MethodSpec,
        ]),
        ["HasFieldMarshal"] = (1, [TableIndex.Field, TableIndex.Param]),
        ["HasDeclSecurity"] = (2, [TableIndex.TypeDef, TableIndex.MethodDef, TableIndex.Assembly]),
        ["MemberRefParent"] = (3, [
            TableIndex.TypeDef, TableIndex.TypeRef, TableIndex.ModuleRef, TableIndex.MethodDef, TableIndex.TypeSpec,
        ]),
        ["HasSemantics"] = (1, [TableIndex.Event, TableIndex.Property]),
        ["MethodDefOrRef"] = (1, [TableIndex.MethodDef, TableIndex.MemberRef]),
        ["MemberForwarded"] = (1, [TableIndex.Field, TableIndex.MethodDef]),
        ["Implementation"] = (2, [TableIndex.File, TableIndex.AssemblyRef, TableIndex.ExportedType]),
        ["CustomAttributeType"] = (3, [TableIndex.MethodDef, TableIndex.MemberRef]),
        ["ResolutionScope"] = (2, [TableIndex.Module, TableIndex.ModuleRef, TableIndex.AssemblyRef, TableIndex.TypeRef]),
        ["TypeOrMethodDef"] = (1, [TableIndex.TypeDef, TableIndex.MethodDef]),
    };

    public Column[] Columns(TableIndex table)
    {
        if ((int)table >= Schema.Length)
        {
            throw new NotSupportedException($"metadata table {table} is not part of an assembly's schema");
        }

        Column[] columns = [.. Schema[(int)table].Split(' ').Select(ToColumn)];
        int size = columns.Sum(c => c.Size);
        if (size != md.GetTableRowSize(table))
        {
            throw new InvalidOperationException(
                $"metadata table {table}: schema row size {size} differs from the image's {md.GetTableRowSize(table)}");
        }

        return columns;
    }

    private Column ToColumn(string token) => token switch
    {
        "u2" => new Column(ColumnKind.Constant, 2),
        "u4" => new Column(ColumnKind.Constant, 4),
        "str" => new Column(ColumnKind.String, (heapSizes & 0x01) != 0 ? 4 : 2),
        "guid" => new Column(ColumnKind.Guid, (heapSizes & 0x02) != 0 ? 4 : 2),
        "blob" => new Column(ColumnKind.Blob, (heapSizes & 0x04) != 0 ? 4 : 2),
        _ when Coded.TryGetValue(token, out (int Bits, TableIndex[] Tables) coded) =>
            new Column(ColumnKind.Index, coded.Tables.Max(md.GetTableRowCount) < (1 << (16 - coded.Bits)) ? 2 : 4),
        _ => new Column(ColumnKind.Index, md.GetTableRowCount(Enum.Parse<TableIndex>(token)) < (1 << 16) ? 2 : 4),
    };
}

/// <summary>
/// Normalizes the Denice assembly-qualified type names inside a custom attribute value
/// ("T, Denice.X, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null", e.g. an enum argument boxed as object): the
/// version and token are blanked and the SerString's compressed length prefix is rewritten to the new length, because
/// the version's length varies between builds. A value cannot be parsed without the referenced assemblies (a boxed
/// enum's size is its underlying type's), so the prefix is found instead: it sits just before a type name this assembly
/// references from that Denice assembly, and its length ends the string exactly at the public key token.
/// </summary>
internal static partial class SerStrings
{
    private const int MaximumTypeNameLength = 1024;

    public static byte[] Normalize(byte[] value, IReadOnlySet<string> ownTypes, IReadOnlySet<string> own, CanonicalHash canon)
    {
        string text = Encoding.Latin1.GetString(value);
        var output = new List<byte>(value.Length);
        int cursor = 0;
        foreach (Match match in QualifiedName().Matches(text))
        {
            if (!own.Contains(match.Groups["assembly"].Value))
            {
                continue;
            }

            canon.Blank(Normalization.AssemblyRefVersions, match.Groups["version"].Value);
            canon.Blank(Normalization.StrongNameKey, match.Groups["token"].Value);
            byte[] replacement = Encoding.Latin1.GetBytes(
                $", {match.Groups["assembly"].Value}, Version=*, Culture={match.Groups["culture"].Value}, PublicKeyToken=*");
            int end = match.Index + match.Length;
            if (FindPrefix(value, text, match.Index, end, cursor, ownTypes) is { } prefix)
            {
                output.AddRange(value[cursor..prefix.Position]);
                output.AddRange(CompressedLength(prefix.Length - match.Length + replacement.Length));
                cursor = prefix.Position + prefix.Size;
            }

            output.AddRange(value[cursor..match.Index]);
            output.AddRange(replacement);
            cursor = end;
        }

        if (cursor == 0)
        {
            return value;
        }

        output.AddRange(value[cursor..]);
        return [.. output];
    }

    // The compressed length just before a referenced Denice type name that ends at the assembly part (", Denice...").
    private static (int Position, int Size, int Length)? FindPrefix(
        byte[] value, string text, int nameEnd, int end, int floor, IReadOnlySet<string> ownTypes)
    {
        for (int nameStart = nameEnd - 1; nameStart > Math.Max(floor, nameEnd - MaximumTypeNameLength); nameStart--)
        {
            if (!ownTypes.Contains(text[nameStart..nameEnd]))
            {
                continue;
            }

            foreach (int size in (int[])[1, 2, 4])
            {
                int position = nameStart - size;
                if (position >= floor && ReadCompressed(value, position) is var (read, length)
                    && read == size && length == end - nameStart)
                {
                    return (position, size, length);
                }
            }
        }

        return null;
    }

    /// <summary>Reads an ECMA-335 II.23.2 compressed unsigned integer: 1, 2 or 4 bytes, big-endian, tagged by the top bits.</summary>
    public static (int Size, int Value) ReadCompressed(byte[] value, int position)
    {
        byte first = value[position];
        if ((first & 0x80) == 0)
        {
            return (1, first);
        }

        if ((first & 0xC0) == 0x80 && position + 1 < value.Length)
        {
            return (2, ((first & 0x3F) << 8) | value[position + 1]);
        }

        if ((first & 0xE0) == 0xC0 && position + 3 < value.Length)
        {
            return (4, ((first & 0x1F) << 24) | (value[position + 1] << 16) | (value[position + 2] << 8) | value[position + 3]);
        }

        return (0, 0);
    }

    private static byte[] CompressedLength(int length) => length switch
    {
        < 0x80 => [(byte)length],
        < 0x4000 => [(byte)(0x80 | (length >> 8)), (byte)length],
        _ => [(byte)(0xC0 | (length >> 24)), (byte)(length >> 16), (byte)(length >> 8), (byte)length],
    };

    [GeneratedRegex(
        @", (?<assembly>[A-Za-z_][\w.]*), Version=(?<version>\d+(\.\d+){0,3}), Culture=(?<culture>[\w-]+), PublicKeyToken=(?<token>null|[0-9a-fA-F]{16})",
        RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 10_000)]
    private static partial Regex QualifiedName();
}

/// <summary>How a file compares with its baseline.</summary>
internal enum Verdict
{
    Identical,
    VersionOnly,
    RealChange,
    Changed,
    New,
    Removed,
}

/// <summary>Compares two manifests and writes the Markdown report.</summary>
internal static class CompareCommand
{
    public static int Run(string currentPath, string? baselinePath)
    {
        BuildManifest current = Load(currentPath);
        BuildManifest? baseline = baselinePath is null ? null : Load(baselinePath);
        if (baseline is not null && baseline.Schema != current.Schema)
        {
            Console.Write(Report.Render(current, baseline: null));
            Console.WriteLine(
                $"(the comparison manifest has schema {baseline.Schema} and this one {current.Schema}: their hashes do not compare)");
            return 0;
        }

        Console.Write(Report.Render(current, baseline));
        return 0;
    }

    internal static BuildManifest Load(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), ManifestJson.Default.BuildManifest)
        ?? throw new InvalidDataException($"{path} holds no manifest");
}

/// <summary>Classifies one file against its baseline.</summary>
internal static class Classifier
{
    public static Verdict Classify(FileFingerprint? before, FileFingerprint? after) => (before, after) switch
    {
        (null, _) => Verdict.New,
        (_, null) => Verdict.Removed,
        _ when string.Equals(before.Raw, after.Raw, StringComparison.Ordinal) => Verdict.Identical,
        _ when before.Normalized is not null
               && string.Equals(before.Normalized, after.Normalized, StringComparison.Ordinal) => Verdict.VersionOnly,
        { before.Normalized: null, before.Error: null, after.Normalized: null, after.Error: null } => Verdict.Changed,
        _ => Verdict.RealChange,
    };

    /// <summary>The normalizations whose blanked values differ between the two builds.</summary>
    public static List<string> Differences(FileFingerprint? before, FileFingerprint? after)
    {
        IReadOnlyDictionary<string, string> b = before?.Normalizations ?? new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, string> a = after?.Normalizations ?? new Dictionary<string, string>(StringComparer.Ordinal);
        return [.. b.Keys.Union(a.Keys, StringComparer.Ordinal)
            .Where(k => !b.TryGetValue(k, out string? x) || !a.TryGetValue(k, out string? y) || !string.Equals(x, y, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
    }

    public static bool Reusable(Verdict verdict) => verdict is Verdict.Identical or Verdict.VersionOnly;

    public static string Label(Verdict verdict) => verdict switch
    {
        Verdict.Identical => "identical",
        Verdict.VersionOnly => "version/signature-only difference",
        Verdict.RealChange => "real change",
        Verdict.Changed => "changed (not an assembly: raw hash only)",
        Verdict.New => "new",
        _ => "removed",
    };
}

/// <summary>Renders the comparison as Markdown for the job's step summary.</summary>
internal static class Report
{
    private const int ListedFiles = 40;

    public static string Render(BuildManifest current, BuildManifest? baseline)
    {
        var md = new StringBuilder();
        string target = current.Context.GetValueOrDefault("rid") ?? "build";
        md.AppendLine(CultureInfo.InvariantCulture, $"### .NET build fingerprint: {target}");
        md.AppendLine();
        md.AppendLine("_Report only: nothing is skipped, reused or failed because of this._");
        md.AppendLine();
        if (baseline is null)
        {
            md.AppendLine(CultureInfo.InvariantCulture,
                $"No earlier manifest to compare with. This run's manifest: {current.Projects.Count} project outputs, {current.Files.Count} files.");
            return md.ToString();
        }

        md.AppendLine(CultureInfo.InvariantCulture, $"Compared with {Describe(baseline)}; this build is {Describe(current)}.");
        md.AppendLine();
        AppendAssemblies(md, current, baseline);
        AppendTests(md, current, baseline);
        AppendOtherFiles(md, current, baseline);
        return md.ToString();
    }

    private static string Describe(BuildManifest manifest)
    {
        IReadOnlyDictionary<string, string> c = manifest.Context;
        string commit = c.GetValueOrDefault("commit") ?? "?";
        return $"run {c.GetValueOrDefault("run") ?? "?"} ({c.GetValueOrDefault("ref") ?? "?"} @ {commit[..Math.Min(7, commit.Length)]}, version {c.GetValueOrDefault("version") ?? "?"})";
    }

    private static void AppendAssemblies(StringBuilder md, BuildManifest current, BuildManifest baseline)
    {
        md.AppendLine("| Assembly | Verdict | Normalized values that differ |");
        md.AppendLine("|---|---|---|");
        foreach (ProjectOutput project in current.Projects)
        {
            FileFingerprint? before = baseline.Files.GetValueOrDefault(project.Assembly);
            FileFingerprint after = current.Files[project.Assembly];
            Verdict verdict = Classifier.Classify(before, after);
            string differs = verdict == Verdict.VersionOnly ? string.Join(", ", Classifier.Differences(before, after)) : string.Empty;
            string error = after.Error ?? before?.Error ?? string.Empty;
            md.AppendLine(CultureInfo.InvariantCulture,
                $"| `{project.Assembly}` | {Classifier.Label(verdict)} | {differs}{(error.Length > 0 ? $" (not normalizable: {error})" : string.Empty)} |");
        }

        foreach (ProjectOutput gone in baseline.Projects.Where(b => current.Projects.All(c => !string.Equals(c.Assembly, b.Assembly, StringComparison.Ordinal))))
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"| `{gone.Assembly}` | removed | |");
        }

        md.AppendLine();
    }

    // A test project's results would be reusable when its own assembly and every Denice assembly it references,
    // transitively, as found in its own output folder, are identical after normalization.
    private static void AppendTests(StringBuilder md, BuildManifest current, BuildManifest baseline)
    {
        md.AppendLine("| Test project | Test results would be reusable | Assemblies checked | Blocking |");
        md.AppendLine("|---|---|---|---|");
        foreach (ProjectOutput test in current.Projects.Where(p => p.Test))
        {
            List<string> closure = Closure(current, test);
            List<string> blocking = [.. closure.Where(path =>
                !Classifier.Reusable(Classifier.Classify(baseline.Files.GetValueOrDefault(path), current.Files[path])))];
            md.AppendLine(CultureInfo.InvariantCulture,
                $"| {test.Project} | {(blocking.Count == 0 ? "yes" : "no")} | {closure.Count} | {string.Join(", ", blocking.Select(b => $"`{Path.GetFileName(b)}`"))} |");
        }

        md.AppendLine();
    }

    private static List<string> Closure(BuildManifest manifest, ProjectOutput test)
    {
        var seen = new SortedSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(test.Assembly);
        while (pending.TryPop(out string? path))
        {
            if (!seen.Add(path) || !manifest.Files.TryGetValue(path, out FileFingerprint? file))
            {
                continue;
            }

            foreach (string reference in file.References ?? [])
            {
                pending.Push($"{test.Directory}/{reference}.dll");
            }
        }

        return [.. seen.Where(manifest.Files.ContainsKey)];
    }

    private static void AppendOtherFiles(StringBuilder md, BuildManifest current, BuildManifest baseline)
    {
        var mains = current.Projects.Select(p => p.Assembly).ToHashSet(StringComparer.Ordinal);
        var changes = current.Files.Keys.Union(baseline.Files.Keys, StringComparer.Ordinal)
            .Where(path => !mains.Contains(path))
            .Select(path => (Path: path, Verdict: Classifier.Classify(baseline.Files.GetValueOrDefault(path), current.Files.GetValueOrDefault(path))))
            .ToList();
        List<(string Path, Verdict Verdict)> differing = [.. changes.Where(c => c.Verdict != Verdict.Identical).OrderBy(c => c.Path, StringComparer.Ordinal)];
        string counts = string.Join("; ", differing.GroupBy(c => c.Verdict).OrderBy(g => g.Key).Select(g =>
            $"{g.Count()} {Classifier.Label(g.Key)}: {string.Join(", ", g.GroupBy(c => Path.GetExtension(c.Path)).OrderByDescending(e => e.Count()).Select(e => $"{e.Count()} {e.Key}"))}"));
        md.AppendLine(CultureInfo.InvariantCulture,
            $"<details><summary>Every other file in the output folders ({changes.Count}): {(differing.Count == 0 ? "all identical" : counts)}</summary>");
        md.AppendLine();
        foreach ((string path, Verdict verdict) in differing.Take(ListedFiles))
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- `{path}`: {Classifier.Label(verdict)}");
        }

        if (differing.Count > ListedFiles)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- ... and {differing.Count - ListedFiles} more (all in the manifests)");
        }

        md.AppendLine();
        md.AppendLine("</details>");
        md.AppendLine();
    }
}
