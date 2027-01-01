// Copyright (c) Denice.ai. All rights reserved.

using Denice.TestHelpers;

namespace Denice.Tests.Shared;

/// <summary>
/// The entry point of a test project with no fixture entry point of its own, in place of the one the test SDK generates
/// (GenerateProgramFile is off): started with <see cref="UnstableTests.Listing"/>, it writes the project's unstable tests
/// (eng/rerun-unstable-tests.py reads them), and started with <see cref="TestCatalog.Argument"/>, the project's test
/// catalog (eng/test-results.py reads it); otherwise it does nothing, as the generated one did. The source file is
/// linked into each test project that needs it.
/// </summary>
internal static class UnstableTestsProgram
{
    private static void Main(string[] args) => _ = UnstableTests.Listed(args, typeof(UnstableTestsProgram).Assembly);
}
