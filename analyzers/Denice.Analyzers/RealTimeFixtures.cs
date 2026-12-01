// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The NAMED set of test code that may read the real clock or wait in real time (DN0042): the hardware and integration fixtures that
/// genuinely measure real time, and nothing else. It is two things, both spelled out here and nowhere else:
/// <list type="bullet">
/// <item>a test method (or a class) carrying <c>[Trait("Category", "GpuHardware")]</c> — the GPU hardware legs, which
/// drive a real GPU, encoder, and window and time what they do;</item>
/// <item>the explicit list of classes below, each matched by its compiled test assembly AND its fully qualified name,
/// so a same-named class elsewhere cannot self-grant. Matching is on the exact enclosing class: a nested class is
/// listed on its own line, never covered by its outer class.</item>
/// </list>
/// There is deliberately no opt-out attribute: growing this set is an explicit, reviewed edit to this file.
/// </summary>
internal static class RealTimeFixtures
{
    private const string CrossPlatformTests = "Denice.CrossPlatform.Tests";
    private const string EngineTests = "Denice.Tests";
    private const string GpuHardwareCategory = "GpuHardware";
    private const string CategoryTraitName = "Category";
    private const string TraitAttributeName = "TraitAttribute";

    // Each named class: its test assembly, its fully qualified name, and why it genuinely measures real time.
    private static readonly ImmutableArray<NamedFixture> NamedClasses = ImmutableArray.Create<NamedFixture>(
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.FixtureChildProcess", "Fixture child process: starts the bounded child, bounds its exit and logs stage times against the real clock."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.DesktopGpuTests", "Linux GPU fixture Main entry point and its scenario helpers, run inside the fixture child process (the Windows GPU class of the same name reads the real clock only in GpuHardware legs)."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.DesktopGpuTests.SpeechRecoveryRun", "Child-process run of the Linux speech-recovery scenario: the real application host and supervisor."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.DesktopExecutionTests", "macOS GPU fixture Main entry point and the scenarios it runs inside the fixture child process."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.BrowserAudioFixture", "macOS browser-audio scenario run by the DesktopExecutionTests fixture Main inside the child process."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.AudioRedirectionProofTests", "Audio redirection proof and reference legs: real audio devices and a real browser, timed in real time."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.AudioRedirectionTtsExtensionTests", "Audio redirection TTS-extension leg: a real browser and speech extension driven in real time."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.AudioProofDriver", "Shared driver of the audio proof legs: paces and measures the real browser's audio in real time."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.RestartingApplicationTests", "A real application server restarted on real sockets; its supervisor's backoff runs on the real clock."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.SpeechExtensionTests", "A real application server and HTTP client on real sockets, driven by the real supervisor."),
        new(CrossPlatformTests, "Denice.CrossPlatform.Tests.LinuxHelperProcessTests", "A real child process (/bin/cat) whose pipes and exit are bounded in real time."),
        new(EngineTests, "Denice.Tests.ApplicationEndpointTests", "A real HTTP and WebSocket application server on real sockets; each socket step is bounded in real time so a broken server fails instead of hanging."),
        new(EngineTests, "Denice.Tests.EngineSystemServicesWiringTests", "Its purpose is the real clock: it proves the real container wires the system clock."));

    /// <summary>
    /// Gets a value indicating whether the code at <paramref name="containingSymbol"/> is in the named real-time set:
    /// inside a member or class carrying <c>[Trait("Category", "GpuHardware")]</c>, or directly inside one of the
    /// named classes.
    /// </summary>
    /// <param name="containingSymbol">The containing symbol of the analyzed operation.</param>
    /// <returns><see langword="true"/> when the code may read the real clock.</returns>
    internal static bool Allows(ISymbol containingSymbol)
    {
        INamedTypeSymbol? enclosing = OwnerClass.EnclosingType(containingSymbol);
        if (enclosing is not null && NamedClasses.Any(named => named.Names(enclosing)))
        {
            return true;
        }

        // A lambda or local function inherits its member's tag, so walk out to the type, checking each symbol.
        for (ISymbol? current = containingSymbol; current is not null && current is not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (IsGpuHardwareTagged(current))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsGpuHardwareTagged(ISymbol symbol)
    {
        return symbol.GetAttributes().Any(attribute =>
            WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.Xunit, TraitAttributeName)
            && attribute.ConstructorArguments.Length == 2
            && string.Equals(attribute.ConstructorArguments[0].Value as string, CategoryTraitName, StringComparison.Ordinal)
            && string.Equals(attribute.ConstructorArguments[1].Value as string, GpuHardwareCategory, StringComparison.Ordinal));
    }

    // One named class. The reason is data so it travels with the entry and cannot drift from it.
    private sealed class NamedFixture(string assembly, string fullName, string reason)
    {
        private static readonly SymbolDisplayFormat FullNameFormat = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

        internal string Reason { get; } = reason;

        internal bool Names(INamedTypeSymbol type)
        {
            return string.Equals(type.ContainingAssembly?.Name, assembly, StringComparison.Ordinal)
                && string.Equals(type.ToDisplayString(FullNameFormat), fullName, StringComparison.Ordinal);
        }
    }
}
