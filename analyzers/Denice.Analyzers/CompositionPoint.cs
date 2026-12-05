// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The designated sites the rules carve out, held here once so a "is this the right site" test is not re-spelled per
/// rule. Each is anchored on full type identity (namespace + name via <see cref="WellKnownType"/>) AND the assembly — a
/// conjunction, so a type merely NAMED the same in another namespace or assembly cannot self-grant the exemption:
/// <list type="bullet">
/// <item>the <b>composition point</b> — <c>Program</c> in <c>Denice.Runtime</c>: the only place
/// <c>ServiceLookup.Start</c> may be called (DN0017);</item>
/// <item>the <b>clock construction site</b> — <c>Registration</c> in <c>Denice.Engine</c> (whose <c>Register</c>
/// registers the clock with the lookup): the only place a direct <c>TimeProvider.System</c> acquisition is legal
/// (DN0015). This is a TYPE-level test: anywhere inside the <c>Registration</c> class qualifies;</item>
/// <item>the <b>container factory method</b> — the static <c>Register</c> on <c>Registration</c> in
/// <c>Denice.Engine</c> and nothing else: the one method from which Engine may reach into
/// <c>Denice.Boundaries</c> (DN0040), the core <c>Denice.CrossPlatform</c> assembly (DN0023), or a per-OS
/// implementation assembly (DN0029), and the one Engine internal the CLI and the test helpers may reach (DN0041).
/// This is a METHOD-level test and is deliberately narrower than the type-level construction site above: another
/// method on the same class does NOT qualify;</item>
/// <item>the two <b>test-helper owners</b> in <c>Denice.TestHelpers</c> — <c>FileSystemOverlay</c>, the only place
/// the shared <c>InMemoryFileSystemStore</c> may be constructed (DN0027), and <c>RealHost</c>, the only place the real
/// temp root may be read through <c>IEnvironment.GetTempDirectory()</c> (AGS5443).</item>
/// </list>
/// </summary>
internal static class CompositionPoint
{
    /// <summary>
    /// The human-readable name of the one container factory method — <c>Denice.Engine.Registration.Register</c>
    /// — as it is spelled in a diagnostic message. Held next to <see cref="IsContainerFactoryMethod"/>, the predicate
    /// that decides it, so the required site is described in exactly the terms the rules test for and the text is
    /// spelled once for DN0040, DN0023, DN0029, and DN0041.
    /// </summary>
    internal const string ContainerFactoryDescription =
        EngineAssembly.Name + "." + ContainerFactoryTypeName + "." + ContainerFactoryMethodName;

    /// <summary>
    /// The human-readable name of the composition point — <c>Denice.Runtime.Program</c> — as it is spelled in a
    /// diagnostic message, held next to <see cref="EnclosesProgram"/>, the predicate that decides it.
    /// </summary>
    internal const string ProgramDescription = RuntimeAssembly.RootNamespace + "." + CompositionTypeName;

    private const string CompositionTypeName = "Program";
    private const string ContainerFactoryTypeName = "Registration";

    // The name of Engine's registration method. Each door-identity owner spells the method name it pins
    // (PlatformFactory spells it for PlatformServices.Register, BoundaryAdapterFactories for Boundaries'
    // Registration.Register): the every-assembly-registers-through-Register shape happens to name them all Register,
    // but they are independent facts about independent types, and collapsing them would let a change to one silently
    // retarget the others.
    private const string ContainerFactoryMethodName = "Register";

    // Cached so no delegate is allocated per analyzed operation.
    private static readonly Func<INamedTypeSymbol?, bool> IsOverlayType =
        type => TestHelperTypes.Is(type, TestHelperTypes.OverlayTypeName);

    private static readonly Func<INamedTypeSymbol?, bool> IsRealHostType =
        type => TestHelperTypes.Is(type, TestHelperTypes.RealHostTypeName);

    /// <summary>
    /// Gets a value indicating whether the composition point — <c>Program</c> in <c>Denice.Runtime</c>, and it alone —
    /// encloses <paramref name="containingSymbol"/>. This is the one place production starts the lookup (DN0017).
    /// </summary>
    /// <param name="containingSymbol">The symbol whose enclosing types are walked.</param>
    /// <returns><see langword="true"/> when <c>Program</c> encloses the symbol.</returns>
    internal static bool EnclosesProgram(ISymbol containingSymbol)
    {
        return EnclosedBy(containingSymbol, IsProgramInCli);
    }

    /// <summary>
    /// Gets a value indicating whether <c>FileSystemOverlay</c> in <c>Denice.TestHelpers</c> encloses
    /// <paramref name="containingSymbol"/>. This is the one place the shared <c>InMemoryFileSystemStore</c> is
    /// constructed (DN0027), so every file service a test layer fakes shares the one store.
    /// </summary>
    /// <param name="containingSymbol">The symbol whose enclosing types are walked.</param>
    /// <returns><see langword="true"/> when <c>FileSystemOverlay</c> encloses the symbol.</returns>
    internal static bool EnclosesOverlay(ISymbol containingSymbol)
    {
        return EnclosedBy(containingSymbol, IsOverlayType);
    }

    /// <summary>
    /// Gets a value indicating whether <c>RealHost</c> in <c>Denice.TestHelpers</c> encloses
    /// <paramref name="containingSymbol"/>. This is the one owner licensed to read the shared OS temp root through
    /// <c>IEnvironment.GetTempDirectory()</c> (temp-root-owner-exemption, AGS5443): it reads the real host's values once,
    /// as plain values the overlay seeds itself from, and the AGS5443 ban stands everywhere else.
    /// </summary>
    /// <param name="containingSymbol">The symbol whose enclosing types are walked.</param>
    /// <returns><see langword="true"/> when <c>RealHost</c> encloses the symbol.</returns>
    internal static bool EnclosesRealHost(ISymbol containingSymbol)
    {
        return EnclosedBy(containingSymbol, IsRealHostType);
    }

    /// <summary>
    /// Gets a value indicating whether the clock construction site — <c>Registration</c> in <c>Denice.Engine</c>, whose
    /// <c>Register</c> registers the clock — encloses <paramref name="containingSymbol"/>. This is the only place a
    /// direct <c>TimeProvider.System</c> acquisition is legal (DN0015): the clock is registered with the lookup there,
    /// and everything else, test code included, gets it from the lookup.
    /// </summary>
    /// <param name="containingSymbol">The symbol whose enclosing types are walked.</param>
    /// <returns><see langword="true"/> when the construction site encloses the symbol.</returns>
    internal static bool EnclosesConstructionSite(ISymbol containingSymbol)
    {
        return EnclosedBy(containingSymbol, IsContainerFactoryType);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="symbol"/> IS the one container factory method — the static
    /// <c>Register</c> declared on the <c>Registration</c> type in namespace AND assembly
    /// <c>Denice.Engine</c> — matched on assembly, namespace, type name, method name, and staticness together, so
    /// a same-named method on a decoy type in another namespace or assembly cannot self-grant the exemption. This is
    /// the narrowest reading of "directly inside <c>Registration.Register</c>": the symbol handed in is the call
    /// site's OWN containing symbol, and a lambda or a local function nested in <c>Register</c>'s body is a distinct
    /// method symbol (<see cref="MethodKind.LambdaMethod"/>/<see cref="MethodKind.LocalFunction"/>), so a call written
    /// inside one is NOT permitted. Widening that takes an explicit rule change.
    /// </summary>
    /// <param name="symbol">The symbol to test — a call site's containing symbol, or a resolved invocation target.</param>
    /// <returns><see langword="true"/> when the symbol is the container factory method itself.</returns>
    internal static bool IsContainerFactoryMethod(ISymbol? symbol)
    {
        return symbol is IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary } method
            && string.Equals(method.Name, ContainerFactoryMethodName, StringComparison.Ordinal)
            && IsContainerFactoryType(method.ContainingType);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is the registration type <c>Registration</c> in
    /// namespace AND assembly <c>Denice.Engine</c>. Exposed so a rule can test a WRITTEN reference to the
    /// container type (DN0041's written-name lens) against the same identity the method-level caller test uses.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is Engine's <c>Registration</c>.</returns>
    internal static bool IsContainerFactoryType(INamedTypeSymbol? type)
    {
        // Registration in Denice.Engine — the type whose Register method registers the clock and the services under Engine.
        // Anchored on namespace + name AND the compiled assembly name (both are Denice.Engine) through the shared
        // WellKnownType.IsInAssembly conjunction.
        return WellKnownType.IsInAssembly(
            type, EngineAssembly.Name, ContainerFactoryTypeName, EngineAssembly.Name);
    }

    private static bool EnclosedBy(ISymbol containingSymbol, Func<INamedTypeSymbol?, bool> isSite)
    {
        for (INamedTypeSymbol? enclosing = OwnerClass.EnclosingType(containingSymbol);
             enclosing is not null;
             enclosing = enclosing.ContainingType)
        {
            if (isSite(enclosing))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProgramInCli(INamedTypeSymbol? enclosing)
    {
        // The two identity signals are DISTINCT and matched separately by the shared WellKnownType.IsInAssembly
        // conjunction: the Program TYPE by its namespace (Denice.Runtime) + name, and the ASSEMBLY by the CLI's real
        // compiled name ("Denice.Runtime", set by <AssemblyName>Denice.Runtime</AssemblyName>). Using the root namespace for the assembly
        // check would never match the real Program and would permanently, falsely flag the one legitimate composition
        // point (LESSON 1).
        return WellKnownType.IsInAssembly(
            enclosing, RuntimeAssembly.RootNamespace, CompositionTypeName, RuntimeAssembly.CompiledName);
    }
}
