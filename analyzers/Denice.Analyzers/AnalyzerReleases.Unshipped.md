; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md
;
; RETIRED IDs — assigned, then folded into DN0011 RawPrimitiveOnlyInOwnerAnalyzer before any release.
; They count as used and are never reissued. They cannot be listed under '### Removed Rules' because
; that section requires a prior shipped release, and nothing has shipped yet (RS2007).
;   DN0012  DN0013  DN0014  DN0016  DN0021  DN0028
; RETIRED with the move to the service lookup (the containers they guarded are gone; a service is a parameter only as a
; stack local, which Tim allows: "temporary storage of a service (stack local variable)"):
;   DN0010  DN0022  DN0031  DN0034
; RETIRED because the container tree that defined its leaf set is gone, and tests now swap any service through the
; lookup (Tim: "make them services so that we can MOCK change anythign at any time"):
;   DN0030
; RETIRED because FileInfoFactory is gone: the IFileInfo/IDirectoryInfo views are made by registered makers in a Register
; method, and DN0045 (a service is made only in its assembly's Register method) covers their construction:
;   DN0033
; RETIRED because the test builder and the container it mirrored are gone: a test layer fakes any type, so there is no
; builder surface to keep complete:
;   DN0019
; RETIRED because DN0045 (a service is made only in its assembly's Register method) fails the build at zero violations,
; and the private-constructor rule it loosened retires with it (Tim, 2026-12-02, "keep-old-loosened": "the new 'made
; only in Register' rule reports until zero violations, then fails the build and the old rule retires"):
;   DN0003

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
DN0001  | Denice.Architecture | Warning | NoClassInAbstractionsAnalyzer
DN0002  | Denice.Design | Warning | ReturnTypesMustNotBeTuplesAnalyzer
DN0004  | Denice.Architecture | Warning | ContractMustNotExposeConcreteTypeAnalyzer
DN0005  | Denice.Architecture | Warning | ContractPublicSurfaceMustMatchInterfaceAnalyzer
DN0006  | Denice.Architecture | Warning | ContractConcreteTypeMustNotBeReferencedAnalyzer
DN0007  | Denice.Architecture | Warning | ContractConcreteTypeMustNotBeCastToAnalyzer
DN0008  | Denice.Architecture | Warning | InteropOnlyInCrossPlatformLibrariesAnalyzer
DN0009  | Denice.Architecture | Warning | NoOsBranchingOutsideCrossPlatformAnalyzer
DN0011  | Denice.Architecture | Warning | RawPrimitiveOnlyInOwnerAnalyzer (folds the former DN0012/0013/0014/0016/0021/0028 and the *Info half of DN0101)
DN0015  | Denice.Architecture | Warning | TimeMustUseTimeProviderAnalyzer
DN0017  | Denice.Architecture | Warning | GuardedConstructionAnalyzer (ServiceLookup.Start and ServiceLookup.Run only in Program in Denice.Runtime)
DN0018  | Denice.Architecture | Warning | TestHelpersOnlyInTestsAnalyzer
DN0020  | Denice.Architecture | Warning | PathPurityAnalyzer
DN0023  | Denice.Architecture | Warning | OneDoorIntoCrossPlatformAnalyzer
DN0024  | Denice.Architecture | Warning | NoStaticServiceHolderAnalyzer
DN0025  | Denice.Architecture | Warning | OneOwnerPerInterfaceAnalyzer
DN0026  | Denice.Architecture | Warning | NoOsSkipInTestsAnalyzer
DN0027  | Denice.Architecture | Warning | GuardedConstructionAnalyzer (InMemoryFileSystemStore constructed only in FileSystemOverlay)
DN0029  | Denice.Architecture | Warning | OneDoorIntoPerOsAnalyzer
DN0032  | Denice.Architecture | Warning | NoCoverageOptOutAnalyzer
DN0035  | Denice.Architecture | Warning | NoLiteralFakeRootAnalyzer
DN0036  | Denice.Architecture | Warning | NoLiteralCaseModeSeedAnalyzer
DN0037  | Denice.Architecture | Warning | NoOsBranchingOutsideCrossPlatformAnalyzer (single-OS branch inside a per-OS implementation library)
DN0038  | Denice.Architecture | Warning | TimeoutMustUseTimeProviderAnalyzer (bounded waits/timeouts flow through the injected TimeProvider)
DN0039  | Denice.Architecture | Warning | NoCallerFilePathAnalyzer ([CallerFilePath] banned production and test alike, wherever the custom analyzers are wired in; reach the base directory through IEnvironment.GetBaseDirectory())
DN0040  | Denice.Architecture | Warning | EngineToBoundariesOneDoorAnalyzer (Engine reaches Denice.Boundaries only through the four permitted adapter factories, and only from Denice.Engine.Registration.Register)
DN0041  | Denice.Architecture | Warning | EngineInternalsOneDoorAnalyzer (the CLI and Denice.TestHelpers reach only the Denice.Engine.Registration.Register invocation among Denice.Engine internals)
DN0042  | Denice.Architecture | Warning | NoRealClockInTestsAnalyzer (test code must not get the real clock: a test assembly must not get TimeProvider, or a type derived from it, from ServiceLookup.Get or Resolver.Get, and a timed wait — a wait/block API given a TimeSpan or millisecond limit other than Timeout.Infinite/InfiniteTimeSpan or zero, or a CancellationTokenSource timeout without a TimeProvider — is real time too; real time only in the named fixtures in RealTimeFixtures)
DN0044  | Denice.Architecture | Warning | NoStoredServiceAnalyzer (never store a service: no instance field, auto-property or captured primary-constructor parameter holds one; call ServiceLookup.Get where it is used)
DN0045  | Denice.Architecture | Warning | ConstructionOnlyInRegisterAnalyzer (a service is made only in its assembly's Register method; its constructors are internal or private)
DN0043  | Denice.Architecture | Warning | DesktopRunOneDoorAnalyzer (a per-OS library reaches the shared desktop run only through DesktopRun.Create(), called from its PlatformServices)
DN0046  | Denice.Architecture | Warning | SettingReadAtUseAnalyzer (setting-read-at-use: the value ISettings.Read returns is never stored in a field or property, instance or static, auto-property or captured primary-constructor parameter; read the setting where it is used and hold it only in a local)
DN0101  | Denice.Architecture | Warning | OsDivergentFilesystemOnlyInCrossPlatformAnalyzer (shrunk to static OS-divergent members, Marshal, and P/Invoke; in every assembly, the six native-use shapes are confined to their library's owner class by the native owner table, which replaced the per-OS DesktopNativeInterop lists)
DN0102  | Denice.Architecture | Warning | PInvokeSignatureMustBeBlittableAnalyzer (no object/dynamic/unconstrained-generic/variadic in a P/Invoke signature)
DN0103  | Denice.Architecture | Warning | MacOsNativeBoolMustBeI1Analyzer (macOS native bool marshalled as UnmanagedType.I1)
DN0104  | Denice.Architecture | Warning | GpuMediaInteropOnlyInHardwareAnalyzer (GPU/graphics/video-encode native libraries and Skia GPU types only in the OS's Denice.CrossPlatform.<OS>.Native assembly, in its owner classes per the native owner table; macOS, Windows and Linux enforced)
DN0105  | Denice.Architecture | Warning | UnsafeOnlyInNativeOwnerAnalyzer (unsafe, pointer and function-pointer types, fixed and address-of only inside a native owner class in a *.Native assembly)
DN0106  | Denice.Architecture | Warning | NoInternalsAcrossProductionAssembliesAnalyzer (a production assembly must not use another production assembly's internals — any type or member reachable only through an InternalsVisibleTo grant; categories from eng/obj/binary-categories.yaml)
DN0107  | Denice.Architecture | Warning | RegistrationOnlyInRegistrationFilesAnalyzer (in a production assembly, every Registrar.Shared, Registrar.Each and Registrar.Add call is in a file named Registration.cs or PlatformServices.cs, the only files the located-types pass reads; and every registration in those files locates a contract the typed service inventory classifies for its exact assembly, #335: the start's steps, each the step of one of the five required startup proof bindings, the permission to start degraded for the Web Audio binding's step alone, a provider of one binding, or a support service; status evidence made there is a bound one; Denice.Composition, test and analyzer assemblies are not checked)
DN0108  | Denice.Architecture | Warning | NoPublicNativeTypesAnalyzer (in a production assembly, no public type or public member signature is or carries a native type: nint, nuint, a pointer, a function pointer, a native struct, a native callback delegate or a COM interface, also inside a generic argument or array; categories from eng/obj/binary-categories.yaml)
DN0109  | Denice.Reliability | Warning | DisposeOwnedObjectsAnalyzer (dispose objects before losing scope: replaces CA2000 with CA2000's analysis rewritten on Roslyn's control flow graph, defaults unchanged; [Owned] and [Borrowed] from Denice.Abstractions.Ownership on a parameter override the default ownership at that parameter, and a method must dispose or pass on an [Owned] parameter and must not dispose a [Borrowed] one)
DN0110  | Denice.Reliability | Warning | DisposeOwnedFieldsAnalyzer (dispose owned fields: replaces CA2213 and CA1001 with their decisions on DN0109's flow analysis; a field holding an [Owned] parameter's object is owned by its type, which must be disposable and dispose it)
DN0111  | Denice.Architecture | Warning | LookupRegisteredOnEveryOsAnalyzer (in a production assembly, every type asked of the lookup — ServiceLookup.Get/All, Resolver.Get/All — is located by a production registration on every OS the assembly ships on; the OSes and their registrations from eng/obj/binary-categories.yaml, whose runsOn lists the located-types and categories passes write)
DN0116  | Denice.Architecture | Warning | NativeCodeOnlyInNativeAssemblyAnalyzer (in a production assembly that is not a *.Native assembly, every native use NativeInteropUse recognizes, all unsafe code, and every native type in a field, property, event, parameter or return type; categories from eng/obj/binary-categories.yaml)
DN0120  | Denice.Architecture | Warning | LocatorSurfaceAnalyzer (the service locator keeps Landorphan's IocServiceLocator shape: in Denice.Composition every visible type and member is on the fixed public surface, InternalsVisibleTo names only Denice.Tests and Denice.TestHelpers, ServiceLookup's public statics are one-line forwards through IServiceLookup/IServiceLookupManager and Instance is IServiceLookup, and the implementation is sealed, not public, with only explicit interface members; in every assembly no member's type carries the implementation, only ServiceLookup makes it, once, and no cast or type test reaches past a locator interface; outside Denice.Composition no code makes a Layer, and only the locator's own tests (Denice.Tests' Composition folder) use a test hook such as Layer.TestHookCreateIsolatedLayer or make another internal type of the lookup)
AGS5443 | Denice.Architecture | Warning | TempRootBackDoorAnalyzer (IEnvironment.GetTempDirectory call sites outside RealHost in Denice.TestHelpers; owned equivalent of Sonar S5443)
DN0113  | Denice.Architecture | Info | NativeValueConfinementAnalyzer (native-value confinement, report only: a native value — nint, nuint, a pointer or a function pointer — exists only as a private field of the one class that creates it from a native call and releases it in its Dispose; reported in any other field, property, parameter, return type, record or interface; P/Invoke declarations, [StructLayout] native structs' fields, locals, and process-lifetime handles in a native owner class are allowed; production assemblies only)
DN0114  | Denice.Reliability | Info | ResourceAnalyzer (Resource rule, report only: a class that owns a native thing — made it, or got it through an [Owned] parameter; a SafeHandle or CriticalHandle owns its handle — is a Resource, reported with what it owns, and a Resource that is not IDisposable is reported; disposable fields' ownership is DN0110's decision)
DN0115  | Denice.Reliability | Info | BorrowedNativeFieldAnalyzer (borrow rule, report only: a native thing or Resource a class does not own is used only inside a method; keeping one it was handed in a field, auto-property, positional record property or captured primary-constructor parameter is reported unless that field is marked [Borrowed])
DN0118  | Denice.Performance | Warning | AllocationFreeAnalyzer (code marked [AllocationFree] (Denice.Composition.AllocationFreeAttribute), which runs on every audio cycle or drawn frame, and every method it calls, followed through the assembly's own code, allocate no managed memory each time they run; one-time first-use allocation is allowed; a call it cannot follow must reach a marked member or one on AllocationFreeLibrary's list; overrides and implementations of a marked member are marked; a throw's operand and a catch's filter and handler are not counted)
DN0124  | Denice.Architecture | Warning | ChecksMonikerFormatAnalyzer (checks-moniker-format: every [Checks] (Denice.TestHelpers.ChecksAttribute) moniker has the valid format, eng/work/workitem.py MONIKER: lower-case letters, digits and hyphens ending in -r<number>, e.g. tabs-r3; no test needs the attribute)
DN0125  | Denice.Architecture | Warning | DesktopRunOneDoorAnalyzer (the start's final transition, #335: in Denice.Desktop only StartupOwner arms the ordinary and degraded boundaries, constructs the cue hit and drives the final animation plan and the mixer's warm-up; only StartupCoordinator constructs a boundary; only CueHit.MixInto itself calls Boundary.TryCommit; HostSound.Inviting is read only by StartupOwner, PageLeadIn and BootShow.Create() and HostSound.FromCue only by StartupOwner; in Denice.Runtime only the THUMP callback Program.RunGui passes to StartupTimelineMaker calls DiagnosticsLaunch.Start; a method group of any of them is reported)
