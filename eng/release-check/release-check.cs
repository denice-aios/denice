// Copyright (c) Denice.ai. All rights reserved.

// Denice release check: a single-file C# program (the eng/fingerprint pattern), run by eng/release-check/check.sh in the
// release job BEFORE a release is published.
//
// Tim, 2026-12-02, on "before publishing, confirm that update would actually give the release to its own channel's
// users. If not, stop and name both versions": "Right." His channels: "A user is on main (published) by default, can be
// invited into dev and fast. ... users do not get fast if they are only on dev, they only get dev or main".
//
// It does not port the updater's choice: it calls it. ReleaseCandidate.Highest (src/Denice.Updates) is the code
// `denice update` uses to pick the newest release on a channel, with DeniceVersion's order, so this check and the updater
// cannot disagree. Denice.Updates lets this tool see its internals (Denice.Updates.csproj, InternalsVisibleTo).
//
//   release-check <releases.json> <tag> <rid>...
//       <releases.json>  GitHub's list of releases (the fields Denice reads), WITH the release about to be published
//       <tag>            that release's tag: 0.1.N-internal (fast), 0.1.N-pre-release (dev) or 0.1.N (main)
//       <rid>...         every platform the release ships a denice-v<version>-<rid>.zip for
//   For every platform, and every update channel the release's own users are on (fast: internal; dev: pre-release;
//   main: stable, and the default, which is stable once a stable release exists), the release must be the one
//   `denice update` picks. Exit 0 when it is everywhere; 1 naming the release and the version that beats it; 2 for a
//   usage error or a tag on no release channel.

#:project ../../src/Denice.Updates/Denice.Updates.csproj
#:property AssemblyName=Denice.ReleaseCheck
#:property TreatWarningsAsErrors=true
#:property AnalysisLevel=latest-recommended
#:property PublishAot=false

using System.Text.Json;
using Denice.Updates;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: release-check <releases.json> <tag> <rid>...");
    return 2;
}

string releasesJson = File.ReadAllText(args[0]);
string tag = args[1];
UpdateChannel[]? channels = DeniceVersion.Parse(tag)?.Channel switch
{
    ReleaseSignature.InternalChannel => [UpdateChannel.Internal],
    ReleaseSignature.PreReleaseChannel => [UpdateChannel.PreRelease],
    "" => [UpdateChannel.Stable, UpdateChannel.PreReleaseUntilStable],
    _ => null,
};
if (channels is null)
{
    Console.Error.WriteLine($"release-check: {tag} is on no release channel (internal, pre-release or stable)");
    return 2;
}

// The release itself, alone: the version its file for each platform carries.
string onlyThisRelease;
using (JsonDocument document = JsonDocument.Parse(releasesJson))
{
    JsonElement[] matches = document.RootElement.EnumerateArray()
        .Where(release => release.TryGetProperty("tag_name", out JsonElement name) && name.ValueKind == JsonValueKind.String
            && string.Equals(name.GetString(), tag, StringComparison.Ordinal))
        .ToArray();
    if (matches.Length != 1)
    {
        Console.Error.WriteLine($"release-check: the list holds {matches.Length} releases tagged {tag}, not 1");
        return 2;
    }

    onlyThisRelease = JsonSerializer.Serialize(matches);
}

bool beaten = false;
foreach (string rid in args[2..])
{
    ReleaseCandidate? release = ReleaseCandidate.Highest(onlyThisRelease, UpdateChannel.Internal, rid);
    if (release is null)
    {
        Console.WriteLine($"release-check: FAIL: {tag} has no release file for {rid}");
        beaten = true;
        continue;
    }

    foreach (UpdateChannel channel in channels)
    {
        ReleaseCandidate? picked = ReleaseCandidate.Highest(releasesJson, channel, rid);
        if (picked is not null && picked.Zip == release.Zip)
        {
            Console.WriteLine($"release-check: ok: {rid}, channel {channel}: denice update picks {release.Version}");
            continue;
        }

        Console.WriteLine($"release-check: FAIL: {rid}, channel {channel}: denice update would pick "
            + $"{picked?.Version.ToString() ?? "nothing"}, not {release.Version}: {picked?.Version.ToString() ?? "nothing"} "
            + $"beats {release.Version} for this release's own users");
        beaten = true;
    }
}

return beaten ? 1 : 0;
