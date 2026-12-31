// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a registration — a <c>Registrar.Shared&lt;T&gt;</c>, <c>Registrar.Each&lt;T&gt;</c> or
/// <c>Registrar.Add&lt;T&gt;</c> call, as <see cref="LocatedRegistrations"/> reads it — in a production assembly's file
/// that is not named <c>Registration.cs</c> or <c>PlatformServices.cs</c>. The build's located-types pass reads only those
/// files, so a registration anywhere else would never make its type a service. The category comes from the build's binary
/// categories file (<see cref="BinaryCategories"/>): test and analyzer assemblies, a compilation given no categories file,
/// and the lookup's own assembly (Denice.Composition) are never reported.
/// <para>
/// A registration in a registration file must also be classified (#335): the contract it locates, by its exact assembly
/// and metadata name, is in the typed service inventory below, as a required startup proof (the plan's steps, each the
/// step of one of the five bindings), the permission a bound step may start degraded under, or a support service with
/// no independent startup proof. Status evidence a registration file makes is the evidence of one of the bindings.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RegistrationOnlyInRegistrationFilesAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0107";

    private const string Category = "Denice.Architecture";

    private const string ScriptingAssembly = "Denice.Scripting";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A production registration is written only in Registration.cs or PlatformServices.cs",
        messageFormat: "The registration of '{0}' is in '{1}'; a production assembly registers only in a file named Registration.cs or PlatformServices.cs",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a production assembly, every Registrar.Shared, Registrar.Each and Registrar.Add call is written in a file named Registration.cs or PlatformServices.cs. The build reads what is located (what the service rules treat as a service) only from those files, so a registration anywhere else would go unseen. Test and analyzer assemblies, and Denice.Composition itself, are not checked.");

    private static readonly DiagnosticDescriptor ClassRule = new(
        id: DiagnosticId,
        title: "A production registration is classified in the service inventory",
        messageFormat: "The registration of '{0}' in {1} is not classified: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a production assembly, every registration written in Registration.cs or PlatformServices.cs locates a contract the service inventory classifies for that assembly, by its exact assembly and metadata name: a required startup proof, the permission a bound proof may start degraded under, or a support service with no independent startup proof. A required startup proof makes the step of one of the five bindings, each permission names a bound step, and the status evidence a registration file makes is a bound one. A new registration is classified explicitly or the build fails (#335).");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule, ClassRule);

    // The five required startup proof bindings, each distinct, named by the status part or audio path it proves: the step
    // the plan runs for it, and for a status step the evidence source it is bound to (Denice.Desktop.Startup.Registration).
    // Which part each status step checks, once, is held by the production plan's test. Each binding is reached through its
    // providers' entries in the inventory, the one list of them.
    private static readonly ProofBinding WebEngineGraphics = new("Denice.Desktop.Startup.StatusStep", "Denice.Desktop.Browser.GraphicsEvidence");

    private static readonly ProofBinding WebEnginePage = new("Denice.Desktop.Startup.StatusStep", "Denice.Desktop.Browser.PageEvidence");

    private static readonly ProofBinding WebServerApplication = new("Denice.Desktop.Startup.StatusStep", "Denice.Desktop.Browser.ServerEvidence");

    private static readonly ProofBinding WebEngineAudio = new("Denice.Desktop.Startup.BrowserAudioStep", null);

    private static readonly ProofBinding DeniceAudio = new("Denice.Desktop.Startup.MixerOutputStep", null);

    // Each classified service: the assembly whose registrations locate it, the contract as the located-types pass names it
    // (LocatedRegistrations.NameOf), its class, and for a provider or the permission the binding it serves. Reviewed against the generated list (eng/obj/located-types/located.tsv,
    // its 205 production assembly/contract pairs); test assemblies, such as the three audio proof assemblies, are not
    // checked. Every entry is exact: no namespace, pattern or future type is accepted.
    private static readonly (string Assembly, string Contract, ServiceClass Class, ProofBinding? Binding)[] Inventory =
    {
        // The start's plan: its steps, each the step of one of the five bindings, and the one permission to start degraded,
        // for the Web Audio binding's step alone.
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Startup.IStartupStep", ServiceClass.StartupStep, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Startup.StartupCoordinator+DegradedPermission", ServiceClass.DegradedPermission, WebEngineAudio),

        // The providers each binding's check reads: the evidence a status step is bound to, or the path an audio step proves.
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Audio.IMixerOutput", ServiceClass.ProofProvider, DeniceAudio),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Browser.IBrowserAudioRedirection", ServiceClass.ProofProvider, WebEngineAudio),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Audio.IMixerOutput", ServiceClass.ProofProvider, DeniceAudio),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Browser.IBrowserAudioRedirection", ServiceClass.ProofProvider, WebEngineAudio),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Audio.IMixerOutput", ServiceClass.ProofProvider, DeniceAudio),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Browser.IBrowserAudioRedirection", ServiceClass.ProofProvider, WebEngineAudio),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.ApplicationPageWatch", ServiceClass.ProofProvider, WebEnginePage),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.GraphicsProcessReporter", ServiceClass.ProofProvider, WebEngineGraphics),
        (EngineAssembly.Name, "Denice.Engine.IApplicationHost", ServiceClass.ProofProvider, WebServerApplication),

        // Support services of Denice.Boundaries: no independent startup proof today.
        (BoundaryAssembly.Name, "Denice.Abstractions.Contracts.IBuildInfo", ServiceClass.Support, null),
        (BoundaryAssembly.Name, "Denice.Abstractions.Contracts.IConsole", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform: no independent startup proof today.
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.DirectoryInfoMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.FileInfoMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IDirectoryEnumerator", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IDirectoryWriter", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IEnvironment", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IFileReader", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IFileWriter", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IPortableFileSystem", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IRandomGenerator", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.Abstractions.Contracts.IUserDataFolder", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.CrossPlatform.Failures.ICallbackFailures", ServiceClass.Support, null),
        (CrossPlatformBoundary.RootName, "Denice.CrossPlatform.FileSystemInfoMaker", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.Linux: no independent startup proof today.
        (CrossPlatformBoundary.LinuxName, "Denice.Abstractions.Contracts.IPlatformHelperProcesses", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Abstractions.Contracts.IPlatformSystem", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Browser.IAlsaRedirection", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Browser.IPulseRedirection", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Browser.ISpeechBridgeObserver", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Browser.ISpeechEngine", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Desktop.LinuxDesktopWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Helpers.HelperProcessMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Posix.ISystemFiles", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Recording.AudioInputMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Linux.Recording.RecordingFileMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.CrossPlatform.Posix.IPosixVariant", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Browser.IChromiumHost", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Browser.IPageSpeech", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Frames.IDesktopWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Frames.IDisplayThreadPriority", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Frames.IReduceMotionSetting", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Frames.IWindowFrames", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxName, "Denice.Desktop.Recording.IVideoEncoder", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.Linux.Native: no independent startup proof today.
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.Hardware.Desktop.IEglGraphics", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.Hardware.Recording.AudioPrimingSkip", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.Hardware.Recording.ICudaCapture", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.Hardware.Recording.ICudaDriver", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.Hardware.Recording.IGstMedia", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.Hardware.Recording.IGstRecorder", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IAlsaPcm", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IAlsaRedirectionHost", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IImagePatcher", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.ILibcFileCalls", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IPulseAudio", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IPulseClient", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IPulseEngineCalls", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IPulseRedirectionHost", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IX11Display", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IX11Settings", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.CrossPlatform.Linux.Native.IX11Window", ServiceClass.Support, null),
        (CrossPlatformBoundary.LinuxNativeName, "Denice.Desktop.Browser.IProcessExits", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.MacOS: no independent startup proof today.
        (CrossPlatformBoundary.MacOsName, "Denice.Abstractions.Contracts.IPlatformSystem", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Browser.AudioOutputRedirection", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Browser.ConverterInputMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Browser.CoreAudioCycle", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Browser.ICoreAudioProbe", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Browser.SpeechRedirection", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Desktop.IBrowserGraphicsCheck", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Desktop.MacGpuWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.MacOS.Recording.RecordedAudioMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.CrossPlatform.Posix.IPosixVariant", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Browser.IChromiumHost", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Browser.IPageSpeech", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Frames.IDesktopWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Frames.IDisplayThreadPriority", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Frames.IReduceMotionSetting", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Frames.IWindowFrames", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsName, "Denice.Desktop.Recording.IVideoEncoder", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.MacOS.Native: no independent startup proof today.
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.Hardware.Desktop.IMetalRendererProbe", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.Hardware.Desktop.IMetalWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.Hardware.Recording.IAudioInput", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.Hardware.Recording.IPixelBuffer", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.Hardware.Recording.IVideoWriter", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IAccessibilityDisplay", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IAppKitApplication", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IAudioToolbox", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.ICodeSigning", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.ICoreFoundation", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.ICoreMedia", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IImagePatcher", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.INativeMemory", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IObjectiveCRuntime", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IPathConfiguration", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.ISpeechSynthesizerHook", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.ISystemControl", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.CrossPlatform.MacOS.Native.IThreadScheduling", ServiceClass.Support, null),
        (CrossPlatformBoundary.MacOsNativeName, "Denice.Desktop.Browser.IProcessExits", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.Posix: no independent startup proof today.
        (CrossPlatformBoundary.PosixName, "Denice.Abstractions.Contracts.IPlatformFileSystem", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.Posix.Native: no independent startup proof today.
        (CrossPlatformBoundary.PosixNativeName, "Denice.CrossPlatform.Posix.Native.ILibcFiles", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.Windows: no independent startup proof today.
        (CrossPlatformBoundary.WindowsName, "Denice.Abstractions.Contracts.IPlatformFileSystem", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Abstractions.Contracts.IPlatformSystem", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Browser.IWindowsRedirectionProbe", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Browser.RedirectedClientMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Browser.WaveOutSourceMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Desktop.IBrowserGpuCopyTermination", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Desktop.WindowsDesktopWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Desktop.WindowsReduceMotion", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Native.Hardware.Recording.INativeReleaseFailures", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Recording.IMfNative", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Recording.MediaSessionMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.CrossPlatform.Windows.Recording.NativeReleaseFailureRecorder", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Browser.IChromiumHost", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Browser.IPageSpeech", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Frames.IDesktopWindow", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Frames.IDisplayThreadPriority", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Frames.IReduceMotionSetting", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Frames.IWindowFrames", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsName, "Denice.Desktop.Recording.IVideoEncoder", ServiceClass.Support, null),

        // Support services of Denice.CrossPlatform.Windows.Native: no independent startup proof today.
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.DeviceEnumeratorMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.IAngle", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.IGpuDevice", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.IGpuFence", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.IGpuSharedFence", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.IGpuTexture", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.IGraphicsAdapters", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.ISharedHandle", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Desktop.ISkiaGpu", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Recording.IMediaReader", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Recording.ISinkWriter", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Recording.IVideoProcessor", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.Hardware.Recording.NativeReleaseKeeper", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IAuthenticode", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.ICefAudioImports", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.ICefImportsProbe", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IComApartment", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IComRuntime", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IComShapes", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IImagePatcher", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IKernelFiles", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IRenderEndpoint", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.ISystemInformation", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IWaveOutHooks", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.CrossPlatform.Windows.Native.IWin32Window", ServiceClass.Support, null),
        (CrossPlatformBoundary.WindowsNativeName, "Denice.Desktop.Browser.IProcessExits", ServiceClass.Support, null),

        // Support services of Denice.Desktop: no independent startup proof today.
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IBrowserDiagnostics", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IGraphicsCrashTrigger", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IGraphicsDiagnostics", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IOrbCameras", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IOrbDisplay", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IPlatformDesktop", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Abstractions.Contracts.IStartupOnline", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Composition.IShutdownHold", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Audio.BrowserMixer", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Audio.IAudioTrace", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Audio.IMixer", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Audio.IRedirectionFailures", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Audio.IRedirectionProbe", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Audio.MixerCore", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.ContainedAudioSinkMaker", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.DesktopRunSession", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.GraphicsAnnouncements", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.GraphicsCrashRequests", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.GraphicsLosses", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.IBrowserView", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.IChromiumRuntime", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.IPlatformBrowser", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.IPlatformBrowserAudioSink", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.IPlatformBrowserFrameSink", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.NoPageSpeech", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Browser.PageModuleCalls", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.DesktopRun", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Frames.IFrameRunner", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Frames.IThreadWait", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Frames.MainCamera", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Frames.MotionPreference", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Frames.OrbStack", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Settings.IBrowserCachePath", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Startup.ILeadInPage", ServiceClass.Support, null),
        (CrossPlatformBoundary.DesktopName, "Denice.Desktop.Startup.StartupOwner", ServiceClass.Support, null),

        // Support services of Denice.Desktop.Native: no independent startup proof today.
        (CrossPlatformBoundary.DesktopNativeName, "Denice.Desktop.Native.ICefRuntimeLoader", ServiceClass.Support, null),

        // Support services of Denice.Engine: no independent startup proof today.
        (EngineAssembly.Name, "Denice.Abstractions.Contracts.IApplicationDiagnostics", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Abstractions.Contracts.IDiagnosticsDisplay", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Abstractions.Contracts.IMachineFacts", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Abstractions.Contracts.IRunClock", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Abstractions.Contracts.IRunControl", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Abstractions.Contracts.IStatus", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.ApplicationConnectionMaker", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.ApplicationDiagnostics", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.ApplicationSessionMaker", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.Diagnostics.DiagnosticsDisplay", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.IApplicationDiagnosticsOwner", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.PartStatus", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.RunClock", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.RunningApplicationMaker", ServiceClass.Support, null),
        (EngineAssembly.Name, "Denice.Engine.StartupTimelineMaker", ServiceClass.Support, null),
        (EngineAssembly.Name, "System.TimeProvider", ServiceClass.Support, null),

        // Support services of Denice.Runtime: no independent startup proof today.
        (RuntimeAssembly.CompiledName, "Denice.Abstractions.Contracts.IRunRecorder", ServiceClass.Support, null),
        (RuntimeAssembly.CompiledName, "Denice.Runtime.RunRecording", ServiceClass.Support, null),

        // Support services of Denice.Scripting: no independent startup proof today.
        (ScriptingAssembly, "Denice.Scripting.Actions.IDiagnosticsActions", ServiceClass.Support, null),
        (ScriptingAssembly, "Denice.Scripting.Actions.IPauseActions", ServiceClass.Support, null),
        (ScriptingAssembly, "Denice.Scripting.Actions.OrbShowings", ServiceClass.Support, null),
        (ScriptingAssembly, "Denice.Scripting.Values.IScriptFacts", ServiceClass.Support, null),

        // Support services of Denice.Settings: no independent startup proof today.
        ("Denice.Settings", "Denice.Abstractions.Contracts.ISettings", ServiceClass.Support, null),
        ("Denice.Settings", "Denice.Abstractions.Contracts.ISettingsManager", ServiceClass.Support, null),
    };

    private static readonly Dictionary<(string Assembly, string Contract), (ServiceClass Class, ProofBinding? Binding)> Classes =
        Inventory.ToDictionary(entry => (entry.Assembly, entry.Contract), entry => (entry.Class, entry.Binding));

    // The required startup proof bindings: those the inventory's proof providers serve.
    private static readonly ProofBinding[] RequiredStartupProofs =
        Inventory.Where(entry => entry.Class == ServiceClass.ProofProvider).Select(entry => entry.Binding!).Distinct().ToArray();

    private static readonly HashSet<string> BoundSteps = new(RequiredStartupProofs.Select(binding => binding.Step), StringComparer.Ordinal);

    private static readonly HashSet<string> BoundEvidence =
        new(RequiredStartupProofs.Where(binding => binding.Evidence is not null).Select(binding => binding.Evidence!), StringComparer.Ordinal);

    private enum ServiceClass
    {
        // A step of the start's plan, which the start proves before it goes online: the step of one of the five bindings.
        StartupStep,

        // The permission to start degraded, for its binding's step alone.
        DegradedPermission,

        // A provider one binding's check reads.
        ProofProvider,

        // A service with no independent startup proof today.
        Support,
    }

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedRules;

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(startContext =>
        {
            if (string.Equals(startContext.Compilation.AssemblyName, ServiceType.LookupAssemblyName, StringComparison.Ordinal)
                || BinaryCategories.Read(startContext.Options, startContext.CancellationToken).CategoryOf(startContext.Compilation) != BinaryCategory.Production)
            {
                return;
            }

            startContext.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
            startContext.RegisterSyntaxNodeAction(AnalyzeEvidence, SyntaxKind.ObjectCreationExpression, SyntaxKind.ImplicitObjectCreationExpression);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!LocatedRegistrations.IsCandidate(context.Node)
            || LocatedRegistrations.Read((InvocationExpressionSyntax)context.Node, context.SemanticModel, context.CancellationToken) is not { } registration)
        {
            return;
        }

        if (LocatedRegistrations.IsRegistrationFile(context.Node.SyntaxTree.FilePath))
        {
            string assembly = context.Compilation.AssemblyName ?? string.Empty;
            string contract = LocatedRegistrations.NameOf(registration.Located, out _) ?? registration.Located.ToDisplayString();
            if (Unclassified(assembly, contract, registration, context.SemanticModel, context.CancellationToken) is { } failure)
            {
                context.ReportDiagnostic(Diagnostic.Create(ClassRule, registration.Site, contract, assembly, failure));
            }

            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            registration.Site,
            registration.Located.ToDisplayString(),
            LocatedRegistrations.FileNameOf(context.Node.SyntaxTree.FilePath)));
    }

    // Why a registration in a registration file is not classified, or null when it is.
    private static string? Unclassified(string assembly, string contract, LocatedRegistration registration, SemanticModel model, CancellationToken cancellationToken)
    {
        if (!Classes.TryGetValue((assembly, contract), out (ServiceClass Class, ProofBinding? Binding) classified))
        {
            return "it is in no class of the service inventory; add it as a support service, or as a required startup proof with its binding";
        }

        if (classified.Class == ServiceClass.StartupStep)
        {
            string? made = registration.Implementation is { } implementation ? LocatedRegistrations.NameOf(implementation, out _) : null;
            return made is not null && BoundSteps.Contains(made)
                ? null
                : $"it makes {made ?? registration.NoImplementation}, which is the step of none of the five required startup proof bindings";
        }

        if (classified.Class == ServiceClass.DegradedPermission)
        {
            string? named = registration.Result is BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: { Count: > 0 } arguments }
                && arguments[0].Expression is TypeOfExpressionSyntax typeOf
                && model.GetTypeInfo(typeOf.Type, cancellationToken).Type is { } step
                    ? LocatedRegistrations.NameOf(step, out _)
                    : null;
            return named is not null && string.Equals(named, classified.Binding!.Step, StringComparison.Ordinal)
                ? null
                : $"the permission names {named ?? "no step type"}; only {classified.Binding!.Step} may start degraded";
        }

        return null;
    }

    // Status evidence made in a production registration file is the evidence source of one of the five bindings.
    private static void AnalyzeEvidence(SyntaxNodeAnalysisContext context)
    {
        if (!LocatedRegistrations.IsRegistrationFile(context.Node.SyntaxTree.FilePath)
            || context.SemanticModel.GetTypeInfo(context.Node, context.CancellationToken).Type is not INamedTypeSymbol made
            || !made.AllInterfaces.Any(IsStatusEvidence)
            || LocatedRegistrations.NameOf(made, out _) is not { } name
            || BoundEvidence.Contains(name))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            ClassRule,
            context.Node.GetLocation(),
            name,
            context.Compilation.AssemblyName ?? string.Empty,
            "it is status evidence bound to none of the five required startup proof bindings"));
    }

    // The status evidence contract of Denice.Desktop's start, by its metadata name and assembly.
    private static bool IsStatusEvidence(INamedTypeSymbol type) =>
        string.Equals(LocatedRegistrations.NameOf(type, out _), "Denice.Desktop.Startup.IStatusEvidence", StringComparison.Ordinal)
        && string.Equals(type.ContainingAssembly?.Name, CrossPlatformBoundary.DesktopName, StringComparison.Ordinal);

    // One required startup proof binding: the step the plan runs for it, and the evidence source a status step is bound to.
    private sealed class ProofBinding
    {
        internal ProofBinding(string step, string? evidence)
        {
            Step = step;
            Evidence = evidence;
        }

        internal string Step { get; }

        internal string? Evidence { get; }
    }
}
