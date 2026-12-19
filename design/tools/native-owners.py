#!/usr/bin/env python3
"""Writes design/data/native-owners.json: every place Denice's production code holds, passes or drives the lifetime of a
native value or native object outside the one class that creates and releases it, from the rules' own reports.

Input: one folder per build of a pushed head (design/tools/native-owners-build.sh writes them). Each holds one subfolder per
RID (osx-arm64, win-x64, linux-x64), each holding one SARIF log per production project, named <Assembly>.sarif, written by
  dotnet build src/<Assembly>/<Assembly>.csproj -c Release --no-dependencies --no-incremental
    -p:DenicePlatformRid=<rid> -p:ErrorLog=<folder>/<rid>/<Assembly>.sarif
after a full build of src/Denice.Runtime for that RID, and a build.json naming the pull request, branch and commit built,
the tree of its src folder, the checkout it was built in (its results' paths are read relative to it), and the rules read
from that build (each rule from exactly one build; every build of the same
src tree, so the file and line of each result mean the same code). The page's Source line names each build's rules, pull
request and commit. The findings are the rules' results, unchanged:
  DN0113 native-value confinement (every result),
  DN0114 Resource rule ("is not IDisposable" and "cannot be decided" results are findings; "is a Resource" results are
         the current owners, listed apart),
  DN0115 borrow rule (every result),
  DN0117 callback hand-off ((c) kept inside the owner, not converted, and (d) leaks to managed code are findings; (a) and
         (b) are counted apart).
The pattern, the area, the callers and the crossings come from DN0119, the native owners report (report only) over the same compilations (each
production type's kind, IDisposable, service, the T of a Denice Handle it derives from, its native fields; members whose
signature carries a native value (a Denice Handle included); every reference from one production type to another Denice type or
member; every call that hands a native value from one type to another).
It decides nothing: it reads the repo's own definitions (NativeThings, DisposalTypes, ServiceType, the native owner table).
An optional second folder (the same build of another branch, e.g. PR #279) is read for its DN0113/DN0114/DN0115 results
and compared.
The script fails on any message it cannot read, any finding it cannot place in an area, and a RID with no SARIF logs.
Run: python3 -I design/tools/native-owners.py <repo-root> <build-folder>... [--compare <compare-folder> <compare-label>]
"""
import json, os, re, sys, urllib.parse
from collections import Counter, defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(os.path.dirname(HERE), 'data', 'native-owners.json')
RIDS = {'osx-arm64': 'macOS', 'win-x64': 'Windows', 'linux-x64': 'Linux'}
RULES = ('DN0113', 'DN0114', 'DN0115', 'DN0117')

PATTERNS = {
    'service-held': 'service-held handle, lifetime driven elsewhere',
    'state-split': 'State split (a *State class holds the native values; a service or Handle drives them)',
    'handle-wrapper': 'Handle wrapper of a managed class (#281)',
    'borrowed-field': 'borrowed native field (#234)',
    'callback-raw': 'raw native value passed across a callback (DN0117 c/d)',
    'signature': 'native value in a property/parameter/return/record',
    'callback-signature': 'other: a native callback\'s own signature',
    'handle-native': 'other: a Handle<native value> record (becomes an owner class; Handle goes away)',
    'not-disposable': 'other: a Resource that is not IDisposable',
    'not-released': 'other: created here, not released in Dispose',
    'undecided': 'other: ownership the rule cannot decide',
}
# Where a native value in a signature sits (pattern "signature" only).
SITES = {
    'service-interface': 'member of a located service interface: callers hold the native value',
    'native-interface': 'member of an interface that is not located (COM or native-shaped)',
    'owner-private': 'private member of a native owner class (stays inside the one class)',
    'private-other': 'private member of a class that is not a native owner',
    'service-class': 'non-private member of a located service class',
    'owner-surface': 'non-private member of a native owner class (not located)',
    'other-class': 'non-private member of another class, struct or record',
}

DN0113 = re.compile(r"^(?P<place>field|property|parameter|return type|record member|interface member|base type) '(?P<name>.+?)' carries the native value '(?P<type>.+)': (?P<why>.+)$")
DN0114_RES = re.compile(r"^'(?P<holder>[^']+)' is a Resource: it owns (?P<owned>.+)$")
DN0114_NOTDISP = re.compile(r"^Resource '(?P<holder>[^']+)' is not IDisposable: make it IDisposable and release (?P<owned>.+)$")
DN0114_UNDEC = re.compile(r"^'(?P<holder>[^']+)' keeps '(?P<name>[^']+)' of type '(?P<type>.+?)', and whether it owns it cannot be decided: (?P<why>.+)$")
DN0115 = re.compile(r"^'(?P<holder>[^']+)' keeps '(?P<name>[^']+)' of type '(?P<type>.+?)', which it does not own \(from (?P<src>.+)\); use it only inside a method, or mark the field \[Borrowed\]$")
DN0117 = re.compile(r"^(?P<place>parameter|return) '(?P<name>[^']+)' \((?P<type>.+)\) of callback '(?P<callback>[^']+)': "
                    r"\((?P<letter>[abcd?])\) (?P<label>[^|]+?) \| receivers: (?P<receivers>.*?) \| uses: (?P<uses>.*)$")
OWNED_TYPE = re.compile(r"'([^']+)' of type '([^']+)'")
CALLBACK_WHY = 'a native callback ([UnmanagedCallersOnly])'

# Areas: (id, OS, name, path patterns). A finding's area is the first whose pattern matches its file (repo-relative).
L, M, W = 'src/Denice.CrossPlatform.Linux', 'src/Denice.CrossPlatform.MacOS', 'src/Denice.CrossPlatform.Windows'
AREAS = [
    ('linux-egl', 'Linux', 'Linux EGL/GLES/Skia GPU and browser frames', [
        rf'^{L}\.Native/Hardware/Desktop/', rf'^{L}/Desktop/(LinuxGpuContext|LinuxOwnedTexture)\.cs',
        rf'^{L}/Browser/(LinuxSharedFrame|LinuxBrowserFrame|DmaBuffer\w*|LinuxDmaBufAttributes)\.cs']),
    ('linux-recording', 'Linux', 'Linux recording (CUDA, GStreamer)', [rf'^{L}\.Native/Hardware/Recording/', rf'^{L}/Recording/']),
    ('linux-x11', 'Linux', 'Linux X11 windows and settings', [
        rf'^{L}\.Native/(I?X11\w*|LinuxWindowEvent\w*)\.cs', rf'^{L}/Desktop/(LinuxWindow|LinuxReduceMotion|XSettings|LinuxDesktopWindow)\.cs']),
    # The redirection's trace (AudioTrace.Call/OwnHandle, IRedirectionProbe, NoRedirectionProbe) takes the intercepted
    # Linux stream as a Handle; step 9's stand-ins replace it, so these files are the Linux audio area's (review pr302-1).
    # The macOS NoCoreAudioProbe's two trace members change with them in step 9 (its file also holds the macOS
    # OnControl(unit), so it stays in the macOS audio area).
    ('linux-audio', 'Linux', 'Linux audio (PulseAudio, ALSA, browser audio redirection and its trace)', [
        rf'^{L}\.Native/I?(Pulse|Alsa)\w*(\.\w+)?\.cs', rf'^{L}/Browser/',
        r'^src/Denice\.Desktop/Audio/(AudioTrace|IRedirectionProbe|NoRedirectionProbe)\.cs$']),
    ('linux-patching', 'Linux', 'Linux image patching (ELF, symbol lookup)', [
        rf'^{L}\.Native/(Elf\w*|LinuxImagePatcher|LoadedImage|PatchedImage|IImagePatcher|ISymbolLookupTarget|OwnHandles|MadeHere|I?LibcFileCalls|LinuxProcessExits)\.cs']),
    ('mac-metal', 'macOS', 'macOS Metal GPU window', [rf'^{M}\.Native/Hardware/Desktop/', rf'^{M}/Desktop/']),
    ('mac-recording', 'macOS', 'macOS recording (AVFoundation, CoreMedia, CoreVideo)', [
        rf'^{M}\.Native/Hardware/Recording/', rf'^{M}/Recording/', rf'^{M}\.Native/I?CoreMedia\.cs', rf'^{M}\.Native/PresentationTime\.cs']),
    ('mac-audio', 'macOS', 'macOS audio (AudioToolbox, speech, browser audio redirection)', [
        rf'^{M}\.Native/I?(Audio\w*|ClientRenderCallback|ConverterReference|OpenedConverter|OutputCycle|OutputUnitFormat|RenderBufferList|Speech\w*|ISpeech\w*)\.cs',
        rf'^{M}/Browser/']),
    ('mac-patching', 'macOS', 'macOS image patching (rebinding, method replacement)', [
        rf'^{M}\.Native/(MacImagePatcher|Rebound\w*|MethodReplacement|IImagePatcher|OwnHandles|MacProcessExits|NativeMemoryCopier|INativeMemory)\.cs']),
    ('mac-appkit', 'macOS', 'macOS AppKit, Objective-C runtime, Core Foundation, code signing', [
        rf'^{M}\.Native/I?(AppKit\w*|Accessibility\w*|ObjectiveCRuntime|AutoreleasePool|RetainedObject|CoreFoundation|Cocoa\w*|TextRange|SystemControl|CodeSigning|SignedCode\w*|PathConfiguration)\.cs']),
    ('win-d3d', 'Windows', 'Windows ANGLE/Direct3D 11/Skia GPU and browser frames', [
        rf'^{W}\.Native/Hardware/Desktop/', rf'^{W}/Desktop/(?!WindowsWindow\.cs|WindowsReduceMotion\.cs)']),
    ('win-recording', 'Windows', 'Windows recording (Media Foundation)', [rf'^{W}\.Native/Hardware/Recording/', rf'^{W}/Recording/']),
    ('win-window', 'Windows', 'Windows Win32 window', [
        rf'^{W}\.Native/(I?Win32Window\w*|Window\w*|PointerButton|ClientPosition)\.cs', rf'^{W}/Desktop/(WindowsWindow|WindowsReduceMotion)\.cs']),
    ('win-audio', 'Windows', 'Windows audio (WASAPI, waveOut, SAPI, browser audio redirection)', [
        rf'^{W}\.Native/I?(Audio\w*|IMM\w*|Redirect\w*|Render\w*|DefaultDevice\w*|DeviceEnumeratorMaker|WaveOut\w*|IWaveOut\w*|WaveFormat|SapiOutputStream|ISpStreamFormat|IStream|ISequentialStream|CefAudio\w*|ICefAudio\w*|IRedirectedRenderClient|IRenderOutput|IRenderEndpoint|BorrowedEvent)\.cs',
        rf'^{W}/Browser/']),
    ('win-com', 'Windows', 'Windows COM runtime, activation hooks, Authenticode, system', [
        rf'^{W}\.Native/I?(Com\w*|Authenticode|Wintrust\w*|WinRtActivationHooks|CefActivation|TaskMemoryHandle|KernelFiles|SystemInformation|Overlapped)\.cs',
        rf'^{W}/Windows/']),
    ('win-patching', 'Windows', 'Windows image patching (PE imports)', [
        rf'^{W}\.Native/(PeImport\w*|WindowsImagePatcher|IImagePatcher|NoCefImportsProbe|ICefImportsProbe|OwnHandles|WindowsProcessExits|Hardware/OwnHandles)\.cs']),
    # The browser-frame hand-off in Denice.Desktop (DesktopRun.OnAcceleratedFrame, IWindowFrames.ImportBrowserFrame,
    # DesktopFrames.Import) moved from step 1 to step 18 with IBrowserFrame, so its files are the CEF area's. The CEF
    # library's native code (CefRuntimeLoader, the paint and audio handlers) moved to Denice.Desktop.Native in #290.
    ('cef', 'all', 'CEF runtime and browser-frame hand-off (shared Denice.Desktop)', [r'^src/Denice\.Desktop\.Native/', r'^src/Denice\.Desktop/Browser/', r'^src/Denice\.Desktop/(DesktopRun|Frames/DesktopFrames|Frames/IWindowFrames)\.cs$']),
    ('desktop-shared', 'all', 'Shared desktop mixer and orb drawing (Denice.Desktop)', [r'^src/Denice\.Desktop/']),
    ('posix', 'all', 'POSIX files (Denice.CrossPlatform.Posix)', [r'^src/Denice\.CrossPlatform\.Posix']),
    ('abstractions-handle', 'all', 'The Handle contract (Denice.Abstractions, Denice.CrossPlatform)', [r'^src/Denice\.Abstractions/', r'^src/Denice\.CrossPlatform/']),
]
AREA_NAMES = {a[0]: a[2] for a in AREAS}


# The refactor plan, one step per area, in landing order. Text only: every count and list on the page comes from the data
# above. "owners" names each target owner class: what its constructor creates and what its Dispose releases.
PLAN = [
    {'area': 'desktop-shared', 'order': 1, 'after': [],
     'shape': 'IMixer.Register/Unregister(Handle) and IRedirectedSource.MixInto(Handle) pass the per-OS mixer streams as opaque Handles (LinuxMixerStream, MacMixerStream, WasapiMixerStream, WaveOutMixerStream) that each OS\'s IRedirectedSource unwraps; OrbScene/ShapeBase keep Skia objects they were handed.',
     'owners': [['IMixerSource (new interface, Denice.Desktop)', 'implemented by the per-OS stream classes (Linux RedirectedStream, Mac RedirectedStream, RedirectedClientSource, WaveOutSource); each mixes itself and joins the mixer itself', 'the stream class leaves the mixer in its own Dispose'],
                ['OrbScene / ShapeBase', 'nothing new: take the SKImage/SKPath as an [Owned] parameter or use it only inside the drawing method', 'dispose what they own']],
     'removes': 'LinuxMixerStream, MacMixerStream, WasapiMixerStream and WaveOutMixerStream (Handle records) and every unwrap of them; IRedirectedSource and its per-OS implementations (LinuxRedirectedSource, RedirectedStreamSource, WindowsRedirectedMixing), since each source mixes itself; MixerClaim.Source becomes IMixerSource.',
     'fit': 'Fits. Cross-OS: one PR changes Denice.Desktop and the stream classes of all three OSes together, so it lands first and alone. Re-scoped to the mixer and the Skia fields: the browser-frame half (IWindowFrames.ImportBrowserFrame, IPlatformBrowserFrameSink.OnAcceleratedFrame, IBrowserFrame, LinuxBrowserFrame) moved to step 18 (CEF), where the per-OS frame owners are made.'},
    {'area': 'win-patching', 'order': 2, 'after': [],
     'shape': 'IImagePatcher passes module bases, slot addresses and function pointers as nint; PeImports keeps the module base it was handed.',
     'owners': [['LoadedModule', 'GetModuleHandle/LoadLibrary of the module it patches', 'FreeLibrary when it loaded it; nothing for a borrowed module'],
                ['PatchedSlot', 'writes the replacement into one import slot (VirtualProtect)', 'writes the original back']],
     'removes': 'nint module and slot parameters on IImagePatcher; PeImports.Module field.',
     'fit': 'Partly: a function address resolved from a loaded image lives as long as the process; it has no release, so the owner is the PatchedSlot (restore), not the address.'},
    {'area': 'linux-patching', 'order': 3, 'after': [],
     'shape': 'IImagePatcher/ISymbolLookupTarget pass ELF bases, slot addresses and symbol addresses as nint; ElfJumpSlots keeps base/RELRO addresses and a name->address map handed in.',
     'owners': [['LoadedImage', 'dlopen of the library (or borrows the running image)', 'dlclose when it opened it'],
                ['PatchedSlot', 'writes one GOT/jump slot (mprotect)', 'writes the original back']],
     'removes': 'ElfJumpSlots address fields (they become private to the LoadedImage that reads them); nint parameters on IImagePatcher.',
     'fit': 'Partly, as on Windows: symbol and slot addresses are process-lifetime; ownership is of the patch, not the address.'},
    {'area': 'mac-patching', 'order': 4, 'after': [],
     'shape': 'IImagePatcher/INativeMemory pass image headers, slot addresses and IMPs as nint; MethodReplacement/ReboundSlot are records of raw addresses.',
     'owners': [['ReboundSlot (class)', 'rebinds one lazy/non-lazy symbol slot', 'restores the original'],
                ['MethodReplacement (class)', 'method_setImplementation', 'puts the original IMP back']],
     'removes': 'the raw-address records MethodReplacement/ReboundSlot (become owner classes); nint parameters on IImagePatcher/INativeMemory.',
     'fit': 'Partly: as on the other OSes the addresses are process-lifetime; the owner is the replacement.'},
    {'area': 'mac-appkit', 'order': 5, 'after': ['mac-patching'],
     'shape': 'IObjectiveCRuntime (114 members) and ICoreFoundation pass every Objective-C and CF object as nint; AppKitApplication keeps NSApplication; Activity keeps a token it was handed; callers retain/release by hand #279 adds IObjectiveCRuntime.FreeGlobalBlock(nint) (a global block made by GlobalBlock is now freed by the hook that made it, so it is no longer process-lifetime) and AppKitApplication.AppKitExport(string) (hands AccessibilityDisplay an AppKit export as nint, so the one AppKit handle stays in AppKitApplication).',
     'owners': [['RetainedObject (exists, SafeHandle)', 'takes a +1 object from alloc/new/copy or retains a borrowed one', 'objc_release / CFRelease'],
                ['AppKitApplication', 'NSApplication sharedApplication + its run state; the one AppKit library handle and the exports looked up in it', 'nothing for the shared app; made IDisposable for what it adds'],
                ['ObjectiveCBlock (class)', 'GlobalBlock: the block, its descriptor and its signature in one allocation', 'frees it in Dispose; the block owner (SpeechSynthesizerHook, AccessibilityDisplay) disposes it'],
                ['Activity', 'beginActivityWithOptions on NSProcessInfo', 'endActivity']],
     'removes': 'nint object parameters and returns on IObjectiveCRuntime/ICoreFoundation for everything that is not a class or selector (those are process-lifetime); global blocks become ObjectiveCBlock owners, so GlobalBlock/FreeGlobalBlock stop passing nint; AppKitApplication.AppKitExport goes away (AppKitApplication reads the export itself and hands the caller a RetainedObject for the notification name); hand retain/release calls in callers.',
     'fit': 'Does not fit as one owner per object: objc_msgSend is a generic call surface. Target: the runtime takes and returns RetainedObject, and raw ids stay inside ObjectiveCRuntime. This is the largest single step.'},
    {'area': 'linux-x11', 'order': 6, 'after': ['linux-patching'],
     'shape': 'IX11Window/IX11Settings are handle-first services over X11WindowState/X11SettingsState (wrapped by X11WindowReference/X11SettingsWatch); IX11Display passes Display* and XIDs as nint/nuint; X11Window keeps the display.',
     'owners': [['X11Connection (class, replaces the Handle<nint> record)', 'XOpenDisplay', 'XCloseDisplay'],
                ['X11Window (owner object, IX11Window per window)', 'XCreateColormap + XCreateWindow on a borrowed X11Connection', 'XDestroyWindow + XFreeColormap'],
                ['X11SettingsWatch (owner object)', 'its own X11Connection + selection watch', 'closes its connection']],
     'removes': 'X11WindowState, X11SettingsState, X11WindowReference, X11SettingsWatch (Handle records); LinuxWindow.Handle and LinuxReduceMotion._watch become the owner interfaces.',
     'fit': 'Fits.'},
    {'area': 'linux-egl', 'order': 7, 'after': ['linux-x11'],
     'shape': 'EglGraphics is a located service that keeps the one display/context/config/surface and drives them step by step (Initialize ... Terminate) for LinuxGpuContext; imports live in EglImportState behind the EglImport Handle; images and syncs are Handle<nint> records.',
     'owners': [['EglDisplay (class)', 'eglGetPlatformDisplay + eglInitialize on an X11Connection', 'eglTerminate'],
                ['EglWindowContext', 'eglCreateContext + eglCreateWindowSurface on an X11Window', 'eglDestroySurface + eglDestroyContext'],
                ['EglImportContext', 'import context + pbuffer + Skia GRContext', 'abandons Skia, destroys pbuffer and context'],
                ['EglImage / GlSync (classes)', 'eglCreateImage from a dmabuf / eglCreateSync', 'eglDestroyImage / eglDestroySync']],
     'removes': 'EglImportState, EglImport; EglGraphics fields _display/_context/_config/_surface; the Handle<nint> records EglContext/EglDisplay/EglImage/GlSync (each becomes the owner class above); LinuxGpuContext._connection becomes the X11Connection owner.',
     'fit': 'Fits; the GL function table (process-lifetime) stays a static of the owner.'},
    {'area': 'linux-recording', 'order': 8, 'after': ['linux-egl'],
     'shape': 'ICudaDriver/ICudaCapture are handle-first over Handle<nint> records (CudaStream, CudaEvent, CudaGraphicsResource, CudaArray); IGstMedia passes every GstElement* as nint; LinuxCudaContext keeps a context it was handed; DeviceFrame sits behind CudaRecordingFrame.',
     'owners': [['CudaContext', 'cuCtxCreate', 'cuCtxDestroy'],
                ['CudaStream / CudaEvent / CudaRegisteredTexture (classes)', 'cuStreamCreate / cuEventCreate / cuGraphicsGLRegisterImage', 'cuStreamDestroy / cuEventDestroy / cuGraphicsUnregisterResource'],
                ['GstPipeline / GstElement', 'gst_pipeline_new / gst_element_factory_make (+ref_sink)', 'gst_object_unref']],
     'removes': 'CudaRecordingFrame (Handle of DeviceFrame), the Handle<nint> CUDA records CudaStream/CudaEvent/CudaGraphicsResource/CudaArray/CudaDriverContext (each becomes an owner class), nint element parameters on IGstMedia, LinuxCudaContext._context/_storageBytes, GstHardwareEncoder._element.',
     'fit': 'Fits once the GL context owner makes the CUDA context and registers its own textures with it (GL texture names and CUDA device pointers are native names: they never leave their owner): see the native-name crossings.'},
    {'area': 'linux-audio', 'order': 9, 'after': ['desktop-shared', 'linux-patching'],
     'shape': 'Redirection callbacks hand raw pa_stream*/pa_context*/snd_pcm_t* to PulseEngineRedirection/AlsaEngineRedirection, which key Dictionary<nint, *State> maps; PulseAudio keeps stream handles and write buffers for callers; IPulseAudio passes every Pulse object as nint; IAlsaPcm is handle-first.',
     'owners': [['PulseMainloop / PulseContext / PulseStream (classes)', 'pa_threaded_mainloop_new / pa_context_new / pa_stream_new', 'pa_threaded_mainloop_free / pa_context_unref / pa_stream_unref'],
                ['AlsaPcm (owner object per PCM)', 'snd_pcm_open', 'snd_pcm_close'],
                ['RedirectedPulseStream / RedirectedAlsaPcm', 'the managed stand-in for one intercepted native stream, made when the hook sees it', 'removed from the hook\'s table when the native side frees it']],
     'removes': 'PulseEngineStreamState, AlsaEnginePcmState, PulseClientPlayback behind PulseClientStream, PulseAudio._streamHandles/WriteBuffers, the Dictionary<nint,...> fields, PulseConnection.Mainloop/Context, Handle<nint> AlsaEnginePcm/AlsaPlayback/PulseEngine* as values. The trace\'s Handle parameters (moved here from step 1 by review pr302-1): AudioTrace.Call (both overloads) and AudioTrace.OwnHandle, IRedirectionProbe.RecordCall/OwnHandle, NoRedirectionProbe and the macOS NoCoreAudioProbe take the stand-in (RedirectedAlsaPcm / RedirectedPulseStream) instead of a Handle.',
     'fit': 'Mostly. The intercepted streams belong to Chromium, not to us: our object is a stand-in whose lifetime the native side drives, so the native pointer is the lookup key inside the hook class only (callbacks convert it to the stand-in first).'},
    {'area': 'mac-metal', 'order': 10, 'after': ['mac-appkit'],
     'shape': 'IMetalWindow (24 members) is handle-first over MetalWindowState/MetalImportState/MetalSignalState behind OpenMetalWindow/MetalImport/MetalSignal; MetalPicture keeps a texture and raw handle it was handed.',
     'owners': [['MetalWindow (owner object per window)', 'NSWindow + CAMetalLayer + MTLDevice/queue + Skia GRContext', 'releases them, abandons Skia'],
                ['MetalImport', 'command queue + GRContext for imported frames', 'releases them'],
                ['MetalSignal', 'MTLSharedEvent', 'releases it'],
                ['MetalPicture', 'the MTLTexture it creates or retains', 'releases it']],
     'removes': 'MetalWindowState, MetalImportState, MetalSignalState and their three Handle records; MacGpuWindow._gpu/_import/_signal become the owner interfaces.',
     'fit': 'Fits.'},
    {'area': 'mac-recording', 'order': 11, 'after': ['mac-appkit', 'mac-metal'],
     'shape': 'IVideoWriter/IAudioInput/IPixelBuffer take VideoWriterState/AudioInputState/PixelBufferState first; the states keep RetainedObjects written by VideoWriter; IPixelBuffer.Surface returns an IOSurfaceRef as nint.',
     'owners': [['VideoWriter (owner object per file)', 'AVAssetWriter + video input + adaptor', 'finishes and releases them'],
                ['AudioInput', 'AVAssetWriterInput for audio', 'releases it'],
                ['PixelBuffer', 'CVPixelBuffer from the pool', 'CVPixelBufferRelease']],
     'removes': 'VideoWriterState, AudioInputState, PixelBufferState, RecordedAudioState field borrowing; the IOSurface nint return (the Metal owner borrows it in one call).',
     'fit': 'Fits.'},
    {'area': 'mac-audio', 'order': 12, 'after': ['desktop-shared', 'mac-appkit', 'mac-patching'],
     'shape': 'IAudioUnitHookTarget and ISpeechSynthesizerHook pass AudioUnit and speech objects as Handle<nint>; SpeechSynthesizerHook keeps blocks and a proxy it never releases; SpeechRedirection keeps synthesizer/utterance Handles; ClientRenderCallback wraps AudioRenderCallback; ConverterReference wraps AudioConverterHandle.',
     'owners': [['AudioConverter (exists as AudioConverterHandle, SafeHandle)', 'AudioConverterNew', 'AudioConverterDispose'],
                ['SpeechSynthesizerHook (IDisposable)', 'its blocks, proxy and listener', 'frees them'],
                ['RedirectedAudioUnit / RedirectedSpeech', 'stand-ins made when the hook sees a unit or utterance', 'dropped when the hook sees it disposed']],
     'removes': 'ClientRenderCallback, ConverterReference (Handle records), the Handle<nint> records AudioUnitReference/SpeechSynthesizerReference/SpeechUtteranceReference (become the stand-in owners), SpeechRedirection Handle fields.',
     'fit': 'Mostly; as on Linux, intercepted units belong to the browser and the hook keys stand-ins by pointer.'},
    {'area': 'win-window', 'order': 13, 'after': ['win-patching'],
     'shape': 'IWin32Window is handle-first over Win32WindowState (Win32WindowReference); WindowsWindow keeps the Handle; the window procedure hands HWND to managed code.',
     'owners': [['Win32Window (owner object per window)', 'RegisterClass + CreateWindowEx', 'DestroyWindow (+UnregisterClass)']],
     'removes': 'Win32WindowState, Win32WindowReference; WindowsWindow.Handle becomes IWin32Window.',
     'fit': 'Fits; the window procedure converts HWND to the owner through the owner\'s own table.'},
    {'area': 'win-d3d', 'order': 14, 'after': ['win-window', 'win-patching'],
     'shape': 'IGraphicsAdapters/IGpuDevice/IGpuTexture/IGpuFence/IGpuSharedFence/ISkiaGpu/IAngle are handle-first over six *State classes behind seven Handle records; NativePointer and shared handles cross as Handle<nint>; WindowsGpuContext/WindowsPicture/WindowsSharedFrame keep Handles.',
     'owners': [['GraphicsAdapters', 'CreateDXGIFactory1', 'releases the factory'],
                ['GpuDevice', 'D3D11CreateDevice (device + context)', 'releases both'],
                ['GpuTexture / GpuFence / GpuSharedFence', 'CreateTexture2D / CreateQuery / CreateFence', 'release them'],
                ['SharedHandle (class)', 'CreateSharedHandle', 'CloseHandle'],
                ['AngleDisplay / AngleContext / AngleSurface / AngleImage', 'eglGetPlatformDisplay+Initialize / eglCreateContext / eglCreate*Surface / eglCreateImage', 'eglTerminate / eglDestroyContext / eglDestroySurface / eglDestroyImage'],
                ['SkiaGpuContext', 'GRGlInterface + GRContext', 'abandons and disposes them']],
     'removes': 'GpuDeviceState, GpuTextureState, GpuFenceState, GpuSharedFenceState, GraphicsAdaptersState, SkiaGpuState; AdapterEnumeration, Direct3DDevice, Direct3DTexture, EventQuery, SharedFence, SkiaContext; the Handle<nint> records AngleConfig/AngleContext/AngleDevice/AngleDisplay/AngleImage/AngleSurface/BorrowedTexture/Direct3DDevicePointer/Direct3DTexturePointer/FenceShare/TextureShare (each becomes an owner class above, or folds into one: see the crossings)',
     'fit': 'Fits once the ANGLE device and display are made inside GpuDevice (the D3D device pointer never leaves it) and Skia wraps GL textures inside the ANGLE context owner: see the owner-to-owner crossings.'},
    {'area': 'win-recording', 'order': 15, 'after': ['win-d3d'],
     'shape': 'ISinkWriter/IVideoProcessor/IMediaReader take SinkWriterState/VideoProcessorState/MediaReaderState (Mp4Writer, VideoProcessing Handles); Nv12Pool and WindowsVideoConverter keep device/processor Handles.',
     'owners': [['Mp4Writer (owner object)', 'MFCreateSinkWriter + byte stream + DXGI device manager', 'Finalize, release them'],
                ['VideoProcessor', 'ID3D11VideoDevice/Context + enumerator + processor', 'releases them'],
                ['MediaReader', 'MFCreateSourceReader', 'releases it']],
     'removes': 'SinkWriterState, VideoProcessorState, MediaReaderState, Mp4Writer and VideoProcessing Handle records; Nv12Pool._device and WindowsVideoConverter._processor become owner interfaces.',
     'fit': 'Fits.'},
    {'area': 'win-com', 'order': 16, 'after': ['win-patching'],
     'shape': 'IComRuntime passes interface pointers, class factories and task memory as nint; ComRuntime keeps the real ActivateAudioInterfaceAsync pointer it was handed; activation hooks hand raw out-pointers on.',
     'owners': [['ComObject<T> (the ComWrappers RCW, exists)', 'CoCreateInstance / activation result', 'Release'],
                ['TaskMemory (TaskMemoryHandle, made IDisposable/SafeHandle)', 'CoTaskMemAlloc result', 'CoTaskMemFree'],
                ['ActivationHook', 'installs the activation patch, keeps the original', 'restores it']],
     'removes': 'nint interface pointers on IComRuntime surfaces; ComRuntime.realActivateAudioInterface field (moves into ActivationHook).',
     'fit': 'Mostly: COM out-pointers inside the hooks are native by necessity and are converted to RCWs at the boundary.'},
    {'area': 'win-audio', 'order': 17, 'after': ['desktop-shared', 'win-com'],
     'shape': 'Redirected WASAPI/waveOut/SAPI objects keep borrowed IMMDevice/IAudioClient/IAudioRenderClient; WaveOutStreams keys a Dictionary<nint,...> by HWAVEOUT; IWaveOutTarget is handle-first; RedirectedAudioClient keeps TaskMemoryHandle and is not IDisposable.',
     'owners': [['RenderStream (owns its device, client, render client)', 'Activate/Initialize/GetService', 'releases them'],
                ['RedirectedWaveOut (stand-in per HWAVEOUT)', 'made when the hook sees waveOutOpen', 'dropped on waveOutClose'],
                ['DefaultDeviceWatch', 'registers the notification client', 'unregisters it']],
     'removes': 'WaveOutStreams Dictionary<nint,...> outside the hook, borrowed COM fields in RenderStream/Redirecting*, BorrowedEvent as a passed value, the Handle<nint> record WaveOutStream (becomes RedirectedWaveOut).',
     'fit': 'Mostly: intercepted waveOut handles belong to the browser; the hook keys stand-ins by handle.'},
    {'area': 'cef', 'order': 18, 'after': ['desktop-shared', 'mac-metal', 'win-d3d', 'linux-egl'],
     'shape': 'CefChromiumRuntime, Client and Application own CEF handlers but are not IDisposable; BrowserHandle keeps a CefBrowser it was handed; ICefRuntimeLoader.CopyAudioPlanes takes a float** as nint; CefAcceleratedPaintInfo.SharedTexture (nint: an IOSurface on macOS, an NT handle on Windows, dmabuf planes on Linux) reaches Denice.Desktop (OnAcceleratedPaint, ChromiumFrames.Forward, IChromiumHost.ForwardFrame) and each OS ForwardFrame, which turns it into BorrowedSurface/BorrowedTexture Handle<nint> records. Moved here from step 1: IWindowFrames.ImportBrowserFrame(Handle) and IPlatformBrowserFrameSink.OnAcceleratedFrame(Handle) (with DesktopRun.OnAcceleratedFrame and DesktopFrames.Import) pass the per-OS frame as an opaque Handle (LinuxBrowserFrame, BorrowedSurface, BorrowedTexture) that per-OS code unwraps.',
     'owners': [['CefChromiumRuntime (IDisposable)', 'Application + Client', 'disposes them'],
                ['BrowserHandle (owner of its CefBrowser reference)', 'takes the browser as [Owned] from OnAfterCreated', 'disposes the proxy'],
                ['CefRuntimeLoader', 'keeps the plane copy private: the audio handler converts float** to spans before calling on', '-'],
                ['Per-OS accelerated frame owner (MetalImportedSurface / OpenedSharedTexture / DmaBufFrame)', 'made by the per-OS host inside OnAcceleratedPaint from CefAcceleratedPaintInfo: retains the IOSurface / opens the NT handle with OpenSharedResource1 / dups the dmabuf fds', 'releases the IOSurface / the opened texture / closes the fds; Denice.Desktop passes only the IBrowserFrame interface on'],
                ['IBrowserFrame (new interface, Denice.Desktop; moved here from step 1)', 'implemented by the per-OS accelerated frame owners above', 'the frame owner releases its GPU frame in Dispose']],
     'removes': 'the nint parameter of ICefRuntimeLoader.CopyAudioPlanes; the borrowed BrowserHandle.browser field; CefAcceleratedPaintInfo in IChromiumHost.ForwardFrame and ChromiumFrames.Forward (the render handler asks the per-OS host for the frame owner and hands on IBrowserFrame); IWindowFrames.ImportBrowserFrame and IPlatformBrowserFrameSink.OnAcceleratedFrame take IBrowserFrame instead of a Handle; LinuxBrowserFrame, BorrowedSurface and BorrowedTexture (Handle records) and every unwrap of them.',
     'fit': 'Fits; CefGlue objects are reference-counted proxies, so "owner" means disposing the proxy. The shared texture is CEF\'s for the length of the callback only, so its owner is made and opened inside the callback.'},
    {'area': 'abstractions-handle', 'order': 19, 'after': ['every area above'],
     'shape': 'Denice.Abstractions declares Handle and Handle<T>; Denice.CrossPlatform and Denice.Desktop contracts carry them.',
     'owners': [],
     'removes': 'Handle and Handle<T> themselves: once every area has replaced its Handle records with owner classes and interfaces, nothing derives from Handle and the two records are deleted. No Handle type remains.',
     'fit': 'Fits: the last step, after every area.'},
]


# What the differences listed under 'compare' come from (read from the differences themselves, PR #279 at 149264f0).
COMPARE_NOTES = [
    'Creation: under PR #279 an unmarked P/Invoke creates nothing, so fields filled from unmarked calls (EglGraphics, GstRecordingGraph, X11Display, AppKitApplication, SpeechSynthesizerHook) move from "owned, not released" to DN0115 borrowed fields until the P/Invoke markings land. Since the markings come last, PR #279 counts more borrowed fields during this refactor that are really owned.',
    'Handle boxes: PR #279 treats a Handle<T> whose T holds nothing native as not native, so the mixer-stream Resources (Linux RedirectedStream, RedirectedClientSource, WaveOutSource) and DeviceFrame owning CudaRecordingFrame drop out of DN0114. The Handle wrappers stay in the code; only the rule stops seeing them.',
    'Releases: PR #279 finds releases through pattern-bound locals and auto-properties (LinuxAlsaOutput, LinuxReduceMotion, LinuxSharedFrame, MacGpuWindow, Nv12Pool, WindowsGpuContext), so fewer "no release found".',
    'Code: PR #279 also changes production code (SpeechSynthesizerHook IDisposable with FreeGlobalBlock, AlsaPcm.OpenPlayback returning the token, WindowsGpuContext no longer keeping _config), which adds or removes single findings.',
]

def fail(msg):
    sys.exit('native-owners.py: ' + msg)


def results(sarif, rules):
    log = json.load(open(sarif, encoding='utf-8-sig'))
    for run in log.get('runs', []):
        for result in run.get('results', []):
            if result.get('ruleId') not in rules:
                continue
            message = result.get('message')
            message = message.get('text') if isinstance(message, dict) else message
            location = (result.get('locations') or [{}])[0]
            physical = location.get('physicalLocation') or {}
            uri = (physical.get('artifactLocation') or {}).get('uri') or (location.get('resultFile') or {}).get('uri') or ''
            region = physical.get('region') or (location.get('resultFile') or {}).get('region') or {}
            yield result['ruleId'], message, uri, region.get('startLine', 0)


def relative(uri, repo):
    path = urllib.parse.unquote(re.sub(r'^file://', '', uri))
    return os.path.relpath(path, repo) if path.startswith('/') else path


def builds(folders):
    """Each build folder's build.json, with its folder: every rule read from exactly one build, all of one src tree."""
    out = []
    for folder in folders:
        path = os.path.join(folder, 'build.json')
        if not os.path.isfile(path):
            fail(f'no build.json in {folder}')
        b = json.load(open(path, encoding='utf-8'))
        b['rules'], b['folder'] = b['rules'].split(','), folder
        out.append(b)
    named = Counter(rule for b in out for rule in b['rules'])
    if sorted(named) != sorted(RULES + ('DN0119',)) or any(n != 1 for n in named.values()):
        fail(f'each of {RULES + ("DN0119",)} must come from exactly one build; the builds name {dict(named)}')
    if len({b['srcTree'] for b in out}) != 1:
        fail(f'the builds are of different src trees: {[(b["commit"], b["srcTree"]) for b in out]}')
    return out


def read(folder, repo, rules):
    """{rid: [(assembly, rule, message, file, line)]} for every RID folder."""
    out = {}
    for rid in RIDS:
        logs = sorted(f for f in os.listdir(os.path.join(folder, rid)) if f.endswith('.sarif'))
        if not logs:
            fail(f'no SARIF logs for {rid} in {folder}')
        out[rid] = [(log[:-6], rule, msg, relative(uri, repo), line)
                    for log in logs for rule, msg, uri, line in results(os.path.join(folder, rid, log), rules)]
    return out


class Facts:
    """The DN0119 facts of every RID, joined: types by full name, members, references."""

    def __init__(self, rows):
        self.types, self.members, self.refs, self.crossings = {}, [], defaultdict(set), []
        self.names, self.candidates = set(), []
        for rid, assembly, text, file, line in rows:
            part = text.split('|')
            if part[0] == 'type':
                (_, name, kind, disposable, service, handle_of, handle_kind, handle_native, native_fields, owner, access,
                 interfaces) = part
                self.types.setdefault(name, {
                    'name': name, 'assembly': assembly, 'kind': kind, 'disposable': disposable == '1', 'service': service == '1',
                    'handleOf': None if handle_of == '-' else handle_of, 'handleKind': handle_kind, 'handleNative': handle_native == '1',
                    'nativeFields': int(native_fields), 'owner': owner == 'owner', 'access': access,
                    'interfaces': [i for i in interfaces.split(',') if i], 'at': f'{file}:{line}', 'file': file, 'rids': set()})['rids'].add(rid)
            elif part[0] == 'member':
                _, holder, member, kind, access, static, pinvoke = part
                self.members.append({'rid': rid, 'holder': holder, 'member': member, 'kind': kind, 'access': access,
                                     'static': static == '1', 'pinvoke': pinvoke == 'pinvoke', 'at': f'{file}:{line}', 'assembly': assembly})
            elif part[0] == 'crossing':
                _, caller, callee, crosses = part
                self.crossings.append({'rid': rid, 'assembly': assembly, 'caller': caller, 'callee': callee, 'crosses': crosses,
                                       'fileLine': f'{file}:{line}'})
            elif part[0] == 'name':
                self.names.add(part[1])
            elif part[0] == 'namecandidate':
                _, caller, callee, crosses, depends = part
                self.candidates.append({'rid': rid, 'assembly': assembly, 'caller': caller, 'callee': callee, 'crosses': crosses,
                                        'fileLine': f'{file}:{line}', 'dependsOn': depends})
            elif part[0] == 'reference':
                _, source, target, files = part
                self.refs[(source, target)].update(f for f in files.split(';') if f)
            else:
                fail(f'cannot read facts: {text}')
        # A member of an interface carries a native name when a class implementing the interface carries one in the
        # member of that name. A name candidate is a crossing when any other assembly's member it reads carries one.
        for name, t in self.types.items():
            for i in t['interfaces']:
                for key in [k for k in self.names if k.startswith(name + '::')]:
                    self.names.add(i + '::' + key.split('::', 1)[1])
        self.crossings += [{k: c[k] for k in ('rid', 'assembly', 'caller', 'callee', 'crosses', 'fileLine')}
                           for c in self.candidates if any(key in self.names for key in c['dependsOn'].split(';'))]
        self.by_short = defaultdict(list)
        for name, t in self.types.items():
            pieces = re.sub(r'<[^<>]*>', '', name).split('.')
            for i in range(len(pieces)):
                self.by_short['.'.join(pieces[i:])].append(t)
        # A Handle wrapper of a managed class: a Denice Handle<T> whose T is not a native value.
        self.wrappers = {n: t for n, t in self.types.items() if t['handleOf'] and t['handleKind'] != 'raw'}
        self.raw_handles = {n: t for n, t in self.types.items() if t['handleOf'] and t['handleKind'] == 'raw'}
        located = {n for n, t in self.types.items() if t['service']}
        self.located_interfaces = {n for n in located if self.types[n]['kind'] == 'Interface'}

    def find(self, short, assembly=None):
        """The type a minimally qualified name names: unique, or the one in the given assembly."""
        exact = [t for t in self.types.values() if t['name'] == short.rstrip('?') or t['name'].endswith('.' + short.rstrip('?'))]
        if len(exact) == 1:
            return exact[0]
        short = re.sub(r'<[^<>]*>', '', short.rstrip('?'))
        found = self.by_short.get(short, [])
        if len(found) > 1 and assembly:
            same = [t for t in found if t['assembly'] == assembly]
            found = same or found
        if len(found) > 1:
            names = {t['name'] for t in found}
            if len(names) > 1:
                return None
        return found[0] if found else None

    def is_service(self, t):
        return t is not None and (t['service'] or any(i in self.located_interfaces for i in t['interfaces']))

    def is_state(self, t):
        """A State split class: the T of a Handle wrapper that holds native things, or a class named *State that holds a
        native thing (IDisposable or not: the service that takes it first drives it either way)."""
        if t is None:
            return False
        if any(w['handleOf'] == t['name'] and w['handleNative'] for w in self.wrappers.values()):
            return True
        return t['kind'] in ('Class', 'record') and t['name'].endswith('State') and t['nativeFields'] > 0


def type_names(text):
    return set(re.findall(r'[A-Za-z_][\w.]*', text))


def classify(f, facts):
    """(pattern, detail) for one finding."""
    rule, holder_t, typ = f['rule'], f['_holder'], f['nativeType'] or ''
    names = type_names(typ)
    wrapper_in_type = [n for n in names if (t := facts.find(n, f['assembly'])) and t['name'] in facts.wrappers]
    state_in_type = [n for n in names if facts.is_state(facts.find(n, f['assembly']))]
    if rule == 'DN0117':
        return 'callback-raw', f"({f['_letter']}) {f['_label']}" + (f"; reaches {f['_receivers']}" if f['_receivers'] else '')
    if rule == 'DN0113' and CALLBACK_WHY in f['message']:
        return 'callback-signature', 'an [UnmanagedCallersOnly] parameter or return; DN0117 judges what the callback does with it'
    if holder_t and holder_t['name'] in facts.wrappers:
        return 'handle-wrapper', f"the wrapper record itself: Handle<{holder_t['handleOf'].split('.')[-1]}>"
    if wrapper_in_type:
        return 'handle-wrapper', 'holds or passes ' + ', '.join(sorted(wrapper_in_type))
    if facts.is_state(holder_t):
        return 'state-split', f"field of the State class {holder_t['name'].split('.')[-1]}"
    if state_in_type:
        return 'state-split', 'holds or passes the State class ' + ', '.join(sorted(state_in_type))
    if holder_t and holder_t['name'] in facts.raw_handles:
        return 'handle-native', f"Handle<{holder_t['handleOf']}> record"
    stored = rule == 'DN0115' or (rule == 'DN0113' and f['place'] == 'field') or (rule == 'DN0114' and f['_kind'] == 'undecided')
    if stored and facts.is_service(holder_t):
        return 'service-held', f"kept by the located service {holder_t['name'].split('.')[-1]}"
    if rule == 'DN0115':
        opaque = '; an opaque Handle (which Handle record it holds is decided at run time)' if 'Handle' in names else ''
        return 'borrowed-field', 'from ' + f['_src'] + opaque
    if rule == 'DN0114':
        return ('not-disposable', 'Resource is not IDisposable') if f['_kind'] == 'not-disposable' else ('undecided', f['_why'])
    if f['place'] == 'field':
        if 'not created here' in f['message']:
            return 'borrowed-field', f['message']
        return 'not-released', f['message']
    return 'signature', site_of(f, facts)


def site_of(f, facts):
    t = f['_holder']
    if t is None:
        return 'other-class'
    if t['kind'] == 'Interface':
        if facts.is_service(t):
            return 'service-interface'
        return 'native-interface'
    if f['_private']:
        return 'owner-private' if t['owner'] else 'private-other'
    if facts.is_service(t):
        return 'service-class'
    return 'owner-surface' if t['owner'] else 'other-class'


def holder_short(place, name):
    if place == 'base type':
        return name
    if place in ('parameter', 'interface member', 'record member', 'property', 'return type', 'field') and "' of '" in name:
        method = name.split("' of '", 1)[1]
        return method.split('(', 1)[0].rsplit('.', 1)[0]
    if place == 'record member' and '.' not in name:
        return name
    return name.split('(', 1)[0].rsplit('.', 1)[0]


def member_of(place, name):
    if "' of '" in name:
        p, method = name.split("' of '", 1)
        return f"{method} parameter '{p}'"
    return name


def m_name(f):
    """The member a DN0113 finding names (a method, property or field), without its type and parameters."""
    if f['rule'] != 'DN0113' or not f.get('member'):
        return None
    text = f['member']
    if ' parameter ' in text:
        text = text.split(' parameter ', 1)[0]
    text = re.sub(r'<[^<>]*>', '', text.split('(', 1)[0])
    name = text.rsplit('.', 1)[-1]
    return '.ctor' if name == f['class'].rsplit('.', 1)[-1] else name


def area_of(file):
    for area_id, _, _, patterns in AREAS:
        if any(re.search(p, file) for p in patterns):
            return area_id
    return None


def findings_of(rows, facts):
    out, owners, handoffs_ok = [], [], []
    access = defaultdict(set)
    for m in facts.members:
        access[(m['holder'], m['member'])].add(m['access'])
    for rid, assembly, rule, message, file, line in rows:
        f = {'rule': rule, 'os': RIDS[rid], 'rid': rid, 'assembly': assembly, 'fileLine': f'{file}:{line}', 'message': message,
             'place': None, 'nativeType': None, '_kind': None}
        if rule == 'DN0113':
            m = DN0113.match(message) or fail(f'cannot read: {message}')
            f.update(place=m['place'], nativeType=m['type'], member=member_of(m['place'], m['name']))
            holder = holder_short(m['place'], m['name'])
        elif rule == 'DN0114':
            if m := DN0114_RES.match(message):
                owners.append({'os': RIDS[rid], 'assembly': assembly, 'class': m['holder'], 'owns': m['owned'], 'fileLine': f['fileLine'],
                               'ownedTypes': sorted({t for _, t in OWNED_TYPE.findall(m['owned'])})})
                continue
            if m := DN0114_NOTDISP.match(message):
                f.update(place='class', _kind='not-disposable', member=m['holder'],
                         nativeType=', '.join(sorted({t for _, t in OWNED_TYPE.findall(m['owned'])})) or m['owned'])
                holder = m['holder']
            elif m := DN0114_UNDEC.match(message):
                f.update(place='field', _kind='undecided', member=f"{m['holder']}.{m['name']}", nativeType=m['type'], _why=m['why'])
                holder = m['holder']
            else:
                fail(f'cannot read: {message}')
        elif rule == 'DN0115':
            m = DN0115.match(message) or fail(f'cannot read: {message}')
            f.update(place='field', member=f"{m['holder']}.{m['name']}", nativeType=m['type'], _src=m['src'])
            holder = m['holder']
        else:
            m = DN0117.match(message) or fail(f'cannot read: {message}')
            if m['letter'] == '?':
                fail(f'DN0117 could not classify: {message}')
            holder = m['callback'].rsplit('.', 1)[0]
            f.update(place='callback ' + m['place'], member=f"{m['callback']} {m['place']} '{m['name']}'", nativeType=m['type'],
                     _letter=m['letter'], _label=m['label'],
                     _receivers=' ; '.join(r for r in ([] if m['receivers'] == 'none' else m['receivers'].split(' ; '))))
            if m['letter'] in 'ab':
                handoffs_ok.append({'os': RIDS[rid], 'callback': m['callback'], 'value': m['name'], 'type': m['type'],
                                    'classification': m['letter'], 'fileLine': f['fileLine']})
                continue
        f['class'] = holder
        f['_holder'] = facts.find(holder, assembly)
        name = m_name(f)
        f['_private'] = bool(f['_holder']) and access.get((f['_holder']['name'], name)) == {'Private'}
        f['pattern'], f['detail'] = classify(f, facts)
        f['site'] = f['detail'] if f['pattern'] == 'signature' else None
        if f['pattern'] == 'signature':
            f['detail'] = SITES[f['detail']]
        f['area'] = area_of(file) or fail(f'no area for {file} ({message})')
        f['holderType'] = f['_holder']['name'] if f['_holder'] else None
        out.append({k: v for k, v in f.items() if not k.startswith('_')})
    return out, owners, handoffs_ok


def distinct(items):
    return list({(i['rule'], i['fileLine'], i['message']): i for i in items}.values())


def counts(items):
    d = distinct(items)
    by = lambda key: dict(sorted(Counter(key(i) for i in d).items()))
    return {
        'findings': len(d),
        'handleFindings': sum(1 for i in d if i['rule'] == 'DN0113' and re.search(r'\bHandle\b', i['nativeType'] or '')),
        'byPattern': {p: sum(1 for i in d if i['pattern'] == p) for p in PATTERNS},
        'byRule': by(lambda i: i['rule']),
        'byArea': by(lambda i: i['area']),
        'bySite': by(lambda i: i['site'] or '-'),
        'byAreaPattern': {a: {p: n for p in PATTERNS if (n := sum(1 for i in d if i['area'] == a and i['pattern'] == p))}
                          for a in AREA_NAMES if any(i['area'] == a for i in d)},
    }


def area_sizes(items, facts):
    """Per area: the types and files the findings sit in, the types that go away (State classes, Handle wrappers), and the
    callers outside those types that reference them or the area's types with findings (from the DN0119 references)."""
    sizes = {}
    for area_id in AREA_NAMES:
        mine = [i for i in distinct(items) if i['area'] == area_id]
        if not mine:
            continue
        holders = {i['holderType'] for i in mine if i['holderType']}
        goes = set()
        for h in list(holders):
            t = facts.types.get(h)
            if t and h in facts.wrappers:
                goes.add(h)
                if facts.wrappers[h]['handleOf'] in facts.types and facts.is_state(facts.types[facts.wrappers[h]['handleOf']]):
                    goes.add(facts.wrappers[h]['handleOf'])
            if t and facts.is_state(t):
                goes.add(h)
                goes.update(w for w, wt in facts.wrappers.items() if wt['handleOf'] == h)
        for i in mine:
            for n in type_names(i['nativeType'] or ''):
                t = facts.find(n, i['assembly'])
                if t and (t['name'] in facts.wrappers or facts.is_state(t)):
                    goes.add(t['name'])
        touched = holders | goes
        callers = defaultdict(set)
        for (source, target), files in facts.refs.items():
            base = target.split('::')[0]
            if base in touched and source not in touched:
                callers[source].update(files)
        callers.pop(None, None)
        files = {i['fileLine'].rsplit(':', 1)[0] for i in mine}
        caller_files = {os.path.relpath(f, REPO) if f.startswith('/') else f for fs in callers.values() for f in fs}
        sizes[area_id] = {
            'findings': len(mine),
            'typesWithFindings': sorted(holders),
            'goesAway': sorted(goes),
            'callers': sorted(callers),
            'filesWithFindings': sorted(files),
            'callerFiles': sorted(caller_files - files),
            'files': len(files | caller_files),
            'types': len(touched | set(callers)),
        }
    # Dependencies: area B depends on area A when B's types (with findings) reference A's types that change.
    owner_area = {}
    for i in distinct(items):
        if i['holderType']:
            owner_area.setdefault(i['holderType'], i['area'])
    for area_id, s in sizes.items():
        deps = Counter()
        for (source, target), _ in facts.refs.items():
            base = target.split('::')[0]
            if source in s['typesWithFindings'] and base in owner_area and owner_area[base] != area_id:
                deps[owner_area[base]] += 1
        s['uses'] = dict(deps)
    return sizes


CROSSING_KINDS = {
    'owner-to-owner': 'between two native owner classes or Resources (or an interface one implements): settled, never',
    'into-service': 'into or out of a located service: goes away when the service hands out owners',
    'other': 'between other classes',
}


# How each pair of owner classes that hands a native value across is restructured so the value never crosses (Tim: an owner
# never hands a raw native value to another owner, even for one call). Keyed by (caller class, callee class), or by the
# callee class alone when every caller is restructured the same way. The one principle: two native values meet only
# inside one class, either because one owner owns both, or because both are instances of the same owner class (which
# reads the other instance's private field).
RESTRUCTURE = {
    'IObjectiveCRuntime': 'Every Objective-C object becomes a RetainedObject, the one owner class for ids: messages are sent by RetainedObject\'s own methods, and an id given as an argument is another RetainedObject whose private id is read inside the same class. Classes and selectors are process-lifetime statics of ObjectiveCRuntime, read only there. The caller holds RetainedObjects and never sees an id.',
    'ObjectiveCRuntime': 'RetainedObject makes itself: alloc/new/copy is called inside a RetainedObject factory, so no id is handed to Own.',
    'ICoreFoundation': 'Core Foundation objects are RetainedObjects too: dictionary and array reads are RetainedObject methods that return RetainedObjects or managed values, and CFRelease is called inside RetainedObject.',
    'CoreFoundation': 'RetainedObject calls CFRelease itself in ReleaseHandle (the P/Invoke moves into RetainedObject).',
    ('RetainedObject', 'ObjectiveCRuntime'): 'RetainedObject calls objc_release itself in ReleaseHandle (the P/Invoke moves into RetainedObject).',
    'RetainedObject': 'RetainedObject makes itself: the creating call (CF*Create, CMSampleBufferCreate, alloc/new/copy) is made inside a RetainedObject factory, so no id is handed to Own.',
    'IMetalWindow': 'MacGpuWindow holds the MetalWindow, MetalImport, MetalSignal and MetalPicture owner objects and calls their methods; no Handle is passed.',
    'IAppKitApplication': 'The autorelease pool is a Pool owner (objc_autoreleasePoolPush in its constructor, Pop in Dispose); events are RetainedObjects; no Handle is passed.',
    'IPixelBuffer': 'Metal <- IOSurface: the Metal texture is made by the PixelBuffer owner itself, as a nested MetalTexture owner that calls newTextureWithDescriptor:iosurface:plane: on the device RetainedObject with its own IOSurface; IPixelBuffer.Surface goes away.',
    'INativeMemory': 'PixelBuffer copies its rows itself while it holds the base-address lock; INativeMemory.CopyRows goes away.',
    'AudioToolbox': 'Each SafeHandle owner calls AudioConverterDispose / AudioComponentInstanceDispose itself in ReleaseHandle.',
    'AudioConverterHandle': 'AudioConverterHandle makes its converter itself (AudioConverterNew in its factory), so AudioToolbox never hands it a raw converter.',
    'AudioOutputUnit': 'AudioOutputUnit makes its unit itself (AudioComponentInstanceNew in its factory), so AudioToolbox never hands it a raw unit.',
    ('AudioToolbox', 'IImagePatcher'): 'AudioToolbox makes its ReboundSlot owners itself: each slot is found and written inside ReboundSlot, with the replacement taken as the hooking class\'s own [UnmanagedCallersOnly] method; no address map is passed to a patcher.',
    ('Win32Window', 'IImagePatcher'): 'Win32Window gets its own module handle (GetModuleHandle inside Win32Window); IImagePatcher.FindModule goes away.',
    'IAudioToolbox': 'RedirectedStream holds the render-callback stand-in owner and calls its Render; no Handle is passed to AudioToolbox.',
    'IAlsaPcm': 'LinuxAlsaOutput holds an AlsaPcm owner (snd_pcm_open in its constructor, snd_pcm_close in Dispose) and calls its methods.',
    'IEglGraphics': 'LinuxSharedFrame holds an EglImportContext owner; dmabuf images and the GL textures made from them are nested owners of EglImportContext (EglImportContext.Image), made with its private display and context; Skia wraps the GL texture inside the same owner, so no GL texture name (a native name) leaves it.',
    'IGstMedia': 'GstPipeline and GstElement owners: linking, properties and state are GstElement methods that take other GstElements, whose pointers are read inside the same class; CudaDriver no longer releases Gst objects (GstElement releases itself).',
    'ICudaDriver': 'CudaContext owns its streams, events, mapped arrays and device allocations (cuMemAlloc names, which are native names) as nested owners (CudaContext.Stream, .Event, .Allocation) that call the driver with the context\'s private handle. CUDA <- GL texture: the context is made by the GL context owner and registration is its nested owner (see ICudaCapture), so the GL name never crosses. GstMedia gets its GstCudaContext from a CudaContext method (gst_cuda_context_new_wrapped inside CudaContext); no CUcontext or video-info pointer crosses.',
    'ICudaCapture': 'CUDA <- GL texture: one owner owns both sides. The GL context owner (EglImportContext) makes the GL textures and the CUDA context bound to the same GL context; registering a texture with CUDA is its nested owner (EglImportContext.CudaTexture), so neither the GL name nor the CUDA context leaves it. The encoder holds the texture owner object, never its GL name.',
    'ISkiaGpu': 'Skia wraps the GL texture inside the ANGLE context owner that bound it (a nested owner of AngleDisplay), so the texture name never leaves it; WindowsGpuContext holds the picture owner.',
    'GpuTexture': 'GpuTexture makes its own GL texture (glGenTextures and glTexStorage2D in its constructor, glDeleteTextures in Dispose) as a nested owner of the GL context owner; EglGraphics no longer hands it a name.',
    'GlPicture': 'GlPicture makes its own ANGLE image and binds its own GL texture (as a nested owner of AngleDisplay, with the texture owner it imports); WindowsGpuContext no longer hands it the image and the name.',
    'DeviceFrame': 'DeviceFrame makes its own copy event as a nested owner of its CudaContext instead of being handed one.',
    'IGpuDevice': 'GpuDevice is an owner object: callers hold it and call its methods. Textures, fences and shared fences are nested owners of GpuDevice (GpuDevice.Texture, .Fence, .SharedFence) made with its private device and context; Copy and OpenSharedTexture are GpuDevice methods taking those nested owners, read inside the same class.',
    'IGpuTexture': 'Textures are nested owners of GpuDevice; their shared NT handle is a nested SharedHandle owner (CreateSharedHandle in its constructor, CloseHandle in Dispose) that the opening GpuDevice reads inside GpuDevice.',
    'IGpuFence': 'Fences are nested owners of GpuDevice (CreateQuery with the device\'s private context); callers hold the fence object.',
    'IGpuSharedFence': 'Shared fences are nested owners of GpuDevice; their NT handle is a nested SharedHandle owner opened inside GpuDevice.',
    'IGraphicsAdapters': 'GraphicsAdapters is an owner object (CreateDXGIFactory1 in its constructor); it makes GpuDevice owners itself, so the factory and adapter never leave it.',
    'GraphicsAdapters': 'GpuDevice is made by GraphicsAdapters, which reads the adapter description inside itself; GpuDevice no longer passes a native DXGI description back.',
    'IAngle': 'ANGLE <- D3D device: the ANGLE device and display are made inside GpuDevice (eglCreateDeviceANGLE with its private ID3D11Device) as a nested AngleDisplay owner; contexts, surfaces and images are nested owners of AngleDisplay, and a surface or image made from a texture is made by the GpuDevice that owns both the texture and the display. No device, display, config or texture pointer crosses.',
    'WindowsGpuContext': 'WindowsDesktopWindow holds the GpuDevice/AngleDisplay owner objects that WindowsGpuContext wraps, and passes the IWin32Window owner (not a Handle) to make its window surface inside AngleDisplay.',
    'WindowsSharedFrame': 'WindowsSharedFrame takes the GpuDevice owner objects (interfaces), not Handles, and opens the browser texture through GpuDevice.',
    'Nv12Pool': 'Nv12Pool takes the GpuDevice owner and keeps GpuDevice.Texture owners; it hands out the texture owner, not a Handle.',
    'ISinkWriter': 'Mp4Writer is an owner object (the sink writer, byte stream and DXGI device manager made in its constructor from a GpuDevice owner, inside GpuDevice\'s video-manager method); WriteVideo takes a GpuDevice.Texture owner read inside the same GpuDevice family.',
    'IComRuntime': 'RedirectedAudioClient holds RCW owners and a TaskMemory owner; the copies to task memory are TaskMemory methods, and Store/Borrow of interface pointers are replaced by RCWs made by ComWrappers inside ComRuntime.',
    'TaskMemoryHandle': 'TaskMemory makes itself (CoTaskMemAlloc in its factory) and frees itself (CoTaskMemFree in ReleaseHandle); no address is handed to Own.',
    'ComRuntime': 'TaskMemory frees itself (CoTaskMemFree in ReleaseHandle); ComRuntime.FreeOwnedTaskMemory goes away.',
}


def crossings_of(facts, owners):
    """Every call that hands a native value from one type to another (DN0119 crossings), one entry per call site, with the
    OSes it is built for, its kind and its area."""
    resources = {o['class'] for o in owners}
    implementers = defaultdict(set)
    for name, t in facts.types.items():
        for i in t['interfaces']:
            implementers[i].add(name)

    def is_owner(name, seen=frozenset()):
        """A native owner class (the owner table), a Resource (DN0114), or an interface one of them implements."""
        t = facts.types.get(name)
        if t is None or name in seen:
            return False
        if t['owner'] or name.split('.')[-1] in resources:
            return True
        return t['kind'] == 'Interface' and any(is_owner(i, seen | {name}) for i in implementers[name])
    seen = {}
    for c in facts.crossings:
        callee_type = c['callee'].split('::')[0]
        key = (c['caller'], c['callee'], c['crosses'], c['fileLine'])
        entry = seen.setdefault(key, {k: c[k] for k in ('caller', 'callee', 'crosses', 'fileLine')} | {'os': set()})
        entry['os'].add(RIDS[c['rid']])
        if 'kind' not in entry:
            if is_owner(c['caller']) and is_owner(callee_type):
                entry['kind'] = 'owner-to-owner'
            elif facts.is_service(facts.types.get(callee_type)):
                entry['kind'] = 'into-service'
            else:
                entry['kind'] = 'other'
            entry['area'] = area_of(c['fileLine'].rsplit(':', 1)[0]) or fail(f"no area for crossing {c['fileLine']}")
            entry['handle'] = 'Handle' in c['crosses']
            entry['nativeName'] = 'native name' in c['crosses']
    out = sorted(seen.values(), key=lambda e: (e['kind'], e['area'], e['callee'], e['caller'], e['fileLine']))
    for e in out:
        e['os'] = sorted(e['os'])
    pairs = defaultdict(lambda: {'crosses': set(), 'sites': []})
    for e in out:
        if e['kind'] == 'owner-to-owner':
            g = pairs[(e['caller'], e['callee'])]
            g['crosses'].update(e['crosses'].split(' ; '))
            g['sites'].append(e['fileLine'])
    def restructure(caller, callee):
        c, m = caller.split('.')[-1], callee.split('::')[0].split('.')[-1]
        return RESTRUCTURE.get((c, m)) or RESTRUCTURE.get(m)
    missing = sorted({(c.split('.')[-1], m.split('::')[0].split('.')[-1]) for c, m in pairs if not restructure(c, m)})
    if missing:
        fail('owner-to-owner crossings with no restructuring: ' + '; '.join(f'{c} -> {m}' for c, m in missing))
    owner_pairs = [{'caller': c, 'callee': m, 'crosses': sorted(g['crosses']), 'sites': sorted(set(g['sites'])),
                    'restructure': restructure(c, m)} for (c, m), g in sorted(pairs.items())]
    names = [e | {'restructure': restructure(e['caller'], e['callee'])} for e in out if e['nativeName']]
    dxgi = [e | {'restructure': restructure(e['caller'], e['callee'])} for e in out
            if e['area'].startswith('win-') and re.search(r'Shared', e['callee'].split('::')[1])]
    return {'kinds': CROSSING_KINDS, 'count': len(out), 'byKind': dict(Counter(e['kind'] for e in out)), 'ownerPairs': owner_pairs,
            'nativeNames': names, 'dxgiShared': dxgi, 'nameCandidates': len(facts.candidates), 'names': len(facts.names),
            'byArea': {a: dict(Counter(e['kind'] for e in out if e['area'] == a)) for a in AREA_NAMES if any(e['area'] == a for e in out)},
            'items': out}


def unreported(facts, items):
    """Methods and properties whose signature carries a native value (DN0119) that DN0113 does not report: the check that
    the rule now sees every Handle in a signature. P/Invokes and fields (the owner's own private fields) are left out."""
    reported = {(i['holderType'], m_name(i)) for i in items if i['rule'] == 'DN0113'}
    out = set()
    for m in facts.members:
        holder = facts.types.get(m['holder'], {})
        if m['pinvoke'] or m['kind'] == 'Field' or (m['member'] == '.ctor' and 'record' in holder.get('kind', '').lower()):
            continue
        name = '.ctor' if m['member'] == '.ctor' else m['member']
        if (m['holder'], name) not in reported and (m['holder'], re.sub(r'<[^<>]*>', '', m['member'])) not in reported:
            out.add((m['holder'], m['member'], m['kind'], m['at']))
    return sorted(out)


REPO = '.'


def main():
    global REPO
    args = sys.argv[1:]
    compare = None
    if '--compare' in args:
        at = args.index('--compare')
        compare, args = args[at + 1:], args[:at]
        if len(compare) != 2:
            fail('--compare takes <compare-folder> <compare-label>')
    if len(args) < 2:
        fail('usage: native-owners.py <repo-root> <build-folder>... [--compare <compare-folder> <compare-label>]')
    REPO = os.path.abspath(os.path.expanduser(args[0]))
    sources = builds(args[1:])
    per_build = [read(b['folder'], b['repo'], tuple(b['rules'])) for b in sources]
    raw = {rid: [row for rows in per_build for row in rows[rid]] for rid in RIDS}
    facts = Facts([(rid, a, msg, file, line) for rid, rows in raw.items() for a, rule, msg, file, line in rows if rule == 'DN0119'])
    rows = [(rid, a, rule, msg, file, line) for rid, rs in raw.items() for a, rule, msg, file, line in rs if rule != 'DN0119']
    items, owners, ok = findings_of(rows, facts)
    items.sort(key=lambda i: (i['area'], i['pattern'], i['assembly'], i['class'], i['fileLine'], i['rule'], i['rid']))
    unplaced = [i for i in items if i['holderType'] is None]

    data = {
        'generatedBy': 'design/tools/native-owners.py',
        'rules': {'DN0113': 'native-value confinement', 'DN0114': 'Resource rule', 'DN0115': 'borrow rule', 'DN0117': 'callback hand-off',
                  'DN0119': 'native owners report'},
        'sources': [{k: b[k] for k in ('rules', 'pr', 'branch', 'commit', 'srcTree')} for b in sources],
        'patterns': PATTERNS,
        'sites': SITES,
        'areas': {a: {'os': o, 'name': n} for a, o, n, _ in AREAS},
        'all': counts(items),
        'perOs': {RIDS[r]: counts([i for i in items if i['rid'] == r]) for r in RIDS},
        'sizes': area_sizes(items, facts),
        'handleWrappers': sorted(({'record': n, 'wraps': t['handleOf'], 'wrapsHoldsNative': t['handleNative'], 'at': t['at'],
                                   'area': area_of(t['file'])} for n, t in facts.wrappers.items()), key=lambda w: w['record']),
        'rawHandles': sorted(({'record': n, 'wraps': t['handleOf'], 'at': t['at'], 'area': area_of(t['file'])}
                              for n, t in facts.raw_handles.items()), key=lambda w: w['record']),
        'stateClasses': sorted(({'class': n, 'at': t['at'], 'area': area_of(t['file']), 'nativeFields': t['nativeFields'],
                                 'wrappedBy': sorted(w for w, wt in facts.wrappers.items() if wt['handleOf'] == n)}
                                for n, t in facts.types.items() if facts.is_state(t)), key=lambda s: s['class']),
        'crossings': crossings_of(facts, owners),
        'unreportedSignatures': unreported(facts, items),
        'owners': owners,
        'callbacksConverted': {'count': len({(c['callback'], c['value'], c['fileLine']) for c in ok}),
                               'byClassification': dict(Counter(c['classification'] for c in
                                                                {(c['callback'], c['value'], c['fileLine']): c for c in ok}.values()))},
        'holderNotResolved': sorted({(i['class'], i['fileLine']) for i in unplaced}),
        'plan': PLAN,
        'compareNotes': {'label': 'PR #279 (one-ownership-tracker, 149264f0), from the three-RID build of Dec 18, before DN0113 counted Handle',
                         'notes': COMPARE_NOTES},
        'items': items,
    }
    missing = set(data['sizes']) - {p['area'] for p in PLAN}
    if missing:
        fail(f'areas with findings and no plan: {sorted(missing)}')
    if compare:
        other = read(compare[0], REPO, ('DN0113', 'DN0114', 'DN0115'))
        mine = {rid: Counter(rule for _, rule, _, _, _ in rs if rule in ('DN0113', 'DN0114', 'DN0115')) for rid, rs in raw.items()}
        theirs = {rid: Counter(rule for _, rule, _, _, _ in rs) for rid, rs in other.items()}
        key = lambda a, rule, msg, file: (rule, a, msg)
        diff = {}
        for rid in RIDS:
            here = {key(a, rule, msg, file) for a, rule, msg, file, _ in raw[rid] if rule in ('DN0113', 'DN0114', 'DN0115')}
            there = {key(a, rule, msg, file) for a, rule, msg, file, _ in other[rid]}
            diff[RIDS[rid]] = {'onlyHere': sorted(here - there), 'onlyThere': sorted(there - here)}
        data['compare'] = {'label': compare[1], 'notes': COMPARE_NOTES, 'countsHere': {RIDS[r]: dict(c) for r, c in mine.items()},
                           'countsThere': {RIDS[r]: dict(c) for r, c in theirs.items()}, 'differences': diff}
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    json.dump(data, open(OUT, 'w', encoding='utf-8'), indent=1, default=sorted)
    a = data['all']
    print(f"wrote {OUT}: {a['findings']} distinct findings; by pattern {a['byPattern']}; holders not resolved {len(data['holderNotResolved'])}")


if __name__ == '__main__':
    main()
