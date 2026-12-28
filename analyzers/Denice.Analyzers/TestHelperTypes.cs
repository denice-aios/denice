// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The simple names of the <c>Denice.TestHelpers</c> types the test-helper rules key on, named once here so the same
/// literal is not repeated across the analyzers that match them. Each lives in the namespace AND the assembly
/// <see cref="TestAssembly.TestHelpersName"/>, and <see cref="Is"/> pairs a name here with that identity through
/// <see cref="WellKnownType"/>. <see cref="StoreTypeName"/> is shared by two rule families — the guarded-construction
/// rule (DN0027) that pins the store's single construction site to <c>FileSystemOverlay</c> through
/// <see cref="IsStoreConstruction"/>, and the two seed-site rules (DN0035/DN0036) that read the store's
/// <c>tempRoot</c>/<c>caseSensitive</c> seed at the single overlay factory <c>FileSystemOverlay.NewOverlay</c>
/// (<see cref="IsOverlayFactory"/>). That factory call — the one place a caller's value is visible, because
/// <c>NewOverlay</c> forwards its own parameters to the constructor — is the single seed site the two rules check; the
/// constructor is only ever reached through <c>NewOverlay</c>, so the constructor call never carries a literal and a
/// check there could never fire. <see cref="RealHostTypeName"/> names the one reader of the real host's temp root
/// (AGS5443's owner exemption).
/// </summary>
internal static class TestHelperTypes
{
    /// <summary>
    /// The shared copy-on-write store type <c>Denice.TestHelpers.InMemoryFileSystemStore</c>. The single owner
    /// of this name: DN0027 pins its construction to <c>FileSystemOverlay</c> through <see cref="IsStoreConstruction"/>,
    /// and DN0035/DN0036 name it as the return type of the overlay factory <c>NewOverlay</c> whose
    /// <c>tempRoot</c>/<c>caseSensitive</c> arguments they read for a literal seed.
    /// </summary>
    internal const string StoreTypeName = "InMemoryFileSystemStore";

    /// <summary>
    /// The overlay type <c>Denice.TestHelpers.FileSystemOverlay</c>: the one place the store is constructed (DN0027),
    /// through its private <see cref="OverlayFactoryMethodName"/> helper, whose <c>tempRoot</c> and
    /// <c>caseSensitive</c> arguments DN0035/DN0036 read for a literal seed.
    /// </summary>
    internal const string OverlayTypeName = "FileSystemOverlay";

    /// <summary>
    /// The single overlay factory helper <c>FileSystemOverlay.NewOverlay</c>. It forwards its own
    /// <c>tempRoot</c>/<c>caseSensitive</c> parameters to the store constructor, so the caller's seed value is visible
    /// only at the call to it — never at the constructor — which is why DN0035/DN0036 inspect its arguments.
    /// </summary>
    internal const string OverlayFactoryMethodName = "NewOverlay";

    /// <summary>
    /// The real host's values type <c>Denice.TestHelpers.RealHost</c>: the one owner that reads the real temp root
    /// through <c>IEnvironment.GetTempDirectory()</c>, once, so the overlay can seed itself from it (AGS5443).
    /// </summary>
    internal const string RealHostTypeName = "RealHost";

    /// <summary>
    /// The environment fake type <c>Denice.TestHelpers.FakeEnvironment</c>. DN0035 reads its <c>Create</c>
    /// factory's <c>home</c>/<c>currentDirectory</c>/<c>tempDirectory</c> arguments for a literal fake root.
    /// </summary>
    internal const string FakeEnvironmentTypeName = "FakeEnvironment";

    /// <summary>
    /// The attribute <c>Denice.TestHelpers.ChecksAttribute</c>, naming a requirement a test checks. DN0124 reads its moniker.
    /// </summary>
    internal const string ChecksTypeName = "ChecksAttribute";

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is the <c>Denice.TestHelpers</c> type named
    /// <paramref name="typeName"/>, matched by namespace + name AND the declaring assembly
    /// (<see cref="TestAssembly.TestHelpersName"/>) through <see cref="WellKnownType.IsInAssembly"/>, so a type merely
    /// NAMED the same in another namespace or assembly does not match. The one owner of that identity for every name
    /// above.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <param name="typeName">One of the type names above.</param>
    /// <returns><see langword="true"/> when the type is that <c>Denice.TestHelpers</c> type.</returns>
    internal static bool Is(INamedTypeSymbol? type, string typeName)
        => WellKnownType.IsInAssembly(type, TestAssembly.TestHelpersName, typeName, TestAssembly.TestHelpersName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="operation"/> constructs the shared copy-on-write store
    /// <c>Denice.TestHelpers.InMemoryFileSystemStore</c> — an <see cref="IObjectCreationOperation"/> whose created
    /// type is that store (<see cref="Is"/>). This is the store-construction predicate the guarded-construction rule
    /// (DN0027) keys on to pin the store's one construction site to <c>FileSystemOverlay</c>; the seed-site rules
    /// (DN0035/DN0036) do NOT read the constructor — they read the overlay factory <c>NewOverlay</c>
    /// (<see cref="IsOverlayFactory"/>) instead, the single site a caller's seed value is visible.
    /// </summary>
    /// <param name="operation">The operation under analysis.</param>
    /// <param name="type">The type <c>MemberUseScanner</c> resolved for the operation (the created type for a
    /// construction).</param>
    /// <returns><see langword="true"/> when the operation constructs the store.</returns>
    internal static bool IsStoreConstruction(IOperation operation, INamedTypeSymbol type)
        => operation is IObjectCreationOperation && Is(type, StoreTypeName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="operation"/> is a call to the single overlay factory
    /// <c>FileSystemOverlay.NewOverlay</c> in <c>Denice.TestHelpers</c> — an <see cref="IInvocationOperation"/> whose
    /// target is a static method named <see cref="OverlayFactoryMethodName"/> on that overlay type (<see cref="Is"/>),
    /// mirroring the <c>FakeEnvironment.Create</c> identity match, so a same-named method on another type or in another
    /// assembly does not match. This is the single owner of the overlay-factory-call predicate the two seed-site rules
    /// share: DN0035 reads the call's <c>tempRoot</c> argument and DN0036 its <c>caseSensitive</c> argument for a
    /// literal seed. This — not the constructor — is where a caller's seed value is visible, because <c>NewOverlay</c>
    /// forwards its own <c>tempRoot</c>/<c>caseSensitive</c> parameters to the store constructor rather than a literal.
    /// </summary>
    /// <param name="operation">The operation under analysis.</param>
    /// <param name="member">The member <c>MemberUseScanner</c> resolved for the operation (the invoked method for an
    /// invocation).</param>
    /// <param name="type">The type <c>MemberUseScanner</c> resolved for the operation (the invoked method's containing
    /// type).</param>
    /// <returns><see langword="true"/> when the operation calls the overlay factory.</returns>
    internal static bool IsOverlayFactory(IOperation operation, ISymbol member, INamedTypeSymbol type)
        => operation is IInvocationOperation
            && member is IMethodSymbol { IsStatic: true }
            && string.Equals(member.Name, OverlayFactoryMethodName, StringComparison.Ordinal)
            && Is(type, OverlayTypeName);
}
