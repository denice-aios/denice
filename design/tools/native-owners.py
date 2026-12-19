#!/usr/bin/env python3
"""Writes design/data/native-owners.json: every place Denice's production code holds, passes or drives the lifetime of a
native value or native object outside the one class that creates and releases it, from the rules' own reports.

Input: a folder with one subfolder per RID (osx-arm64, win-x64, linux-x64), each holding one SARIF log per production
project, named <Assembly>.sarif, written by
  dotnet build src/<Assembly>/<Assembly>.csproj -c Release --no-dependencies --no-incremental
    -p:DenicePlatformRid=<rid> -p:ErrorLog=<folder>/<rid>/<Assembly>.sarif
after a full build of src/Denice.Runtime for that RID. The findings are the rules' results, unchanged:
  DN0113 native-value confinement (every result),
  DN0114 Resource rule ("is not IDisposable" and "cannot be decided" results are findings; "is a Resource" results are
         the current owners, listed apart),
  DN0115 borrow rule (every result),
  DN0117 callback hand-off ((c) kept inside the owner, not converted, and (d) leaks to managed code are findings; (a) and
         (b) are counted apart).
The pattern, the area and the callers come from DN9113, a local report-only facts pass over the same compilations (each
production type's kind, IDisposable, service, the T of a Denice Handle it derives from, its native fields; members whose
signature carries a native value or a Handle; every reference from one production type to another Denice type or member).
It decides nothing: it reads the repo's own definitions (NativeThings, DisposalTypes, ServiceType, the native owner table).
An optional second folder (the same build of another branch, e.g. PR #279) is read for its DN0113/DN0114/DN0115 results
and compared.
The script fails on any message it cannot read, any finding it cannot place in an area, and a RID with no SARIF logs.
Run: python3 -I design/tools/native-owners.py <sarif-folder> <repo-root> [<compare-folder> <compare-label>]
"""
import json, os, re, sys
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
    'handle-native': 'other: a Handle<native value> record',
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
    ('linux-audio', 'Linux', 'Linux audio (PulseAudio, ALSA, browser audio redirection)', [
        rf'^{L}\.Native/I?(Pulse|Alsa)\w*(\.\w+)?\.cs', rf'^{L}/Browser/']),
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
    ('cef', 'all', 'CEF runtime (shared Denice.Desktop)', [r'^src/Denice\.Desktop/Browser/']),
    ('desktop-shared', 'all', 'Shared desktop frames and mixer (Denice.Desktop)', [r'^src/Denice\.Desktop/']),
    ('posix', 'all', 'POSIX files (Denice.CrossPlatform.Posix)', [r'^src/Denice\.CrossPlatform\.Posix']),
]
AREA_NAMES = {a[0]: a[2] for a in AREAS}


# The refactor plan, one step per area, in landing order. Text only: every count and list on the page comes from the data
# above. "owners" names each target owner class: what its constructor creates and what its Dispose releases.
PLAN = [
    {'area': 'desktop-shared', 'order': 1, 'after': [],
     'shape': 'IMixer.Register/Unregister(Handle), IRedirectedSource.MixInto(Handle), IWindowFrames.ImportBrowserFrame(Handle) and IPlatformBrowserFrameSink.OnAcceleratedFrame(Handle) pass per-OS objects as opaque Handles that per-OS code unwraps with TryValue; OrbScene/ShapeBase keep Skia objects they were handed.',
     'owners': [['IMixerSource (new interface, Denice.Desktop)', 'implemented by the per-OS stream classes (Linux RedirectedStream, Mac RedirectedStream, RedirectedClientSource, WaveOutSource)', 'the stream class leaves the mixer in its own Dispose'],
                ['IBrowserFrame (new interface, Denice.Desktop)', 'implemented by the per-OS frame classes (DmaBuffer, the Mac and Windows frame classes)', 'the frame class releases its GPU frame in Dispose'],
                ['OrbScene / ShapeBase', 'nothing new: take the SKImage/SKPath as an [Owned] parameter or use it only inside the drawing method', 'dispose what they own']],
     'removes': 'LinuxMixerStream, MacMixerStream, WasapiMixerStream, WaveOutMixerStream and LinuxBrowserFrame (Handle records) and every TryValue unwrap of them; MixerClaim.Source becomes IMixerSource.',
     'fit': 'Fits. Cross-OS: one PR changes Denice.Desktop and the stream/frame classes of all three OSes together, so it lands first and alone.'},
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
     'removes': 'raw-address records MethodReplacement/ReboundSlot as values; nint parameters on IImagePatcher/INativeMemory.',
     'fit': 'Partly: as on the other OSes the addresses are process-lifetime; the owner is the replacement.'},
    {'area': 'mac-appkit', 'order': 5, 'after': ['mac-patching'],
     'shape': 'IObjectiveCRuntime (114 members) and ICoreFoundation pass every Objective-C and CF object as nint; AppKitApplication keeps NSApplication; Activity keeps a token it was handed; callers retain/release by hand.',
     'owners': [['RetainedObject (exists, SafeHandle)', 'takes a +1 object from alloc/new/copy or retains a borrowed one', 'objc_release / CFRelease'],
                ['AppKitApplication', 'NSApplication sharedApplication + its run state', 'nothing for the shared app; made IDisposable for what it adds'],
                ['Activity', 'beginActivityWithOptions on NSProcessInfo', 'endActivity']],
     'removes': 'nint object parameters and returns on IObjectiveCRuntime/ICoreFoundation for everything that is not a class, selector or block (those are process-lifetime); hand retain/release calls in callers.',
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
     'removes': 'EglImportState, EglImport; EglGraphics fields _display/_context/_config/_surface; Handle<nint> EglContext/EglDisplay/EglImage/GlSync as values; LinuxGpuContext._connection becomes the X11Connection owner.',
     'fit': 'Fits; the GL function table (process-lifetime) stays a static of the owner.'},
    {'area': 'linux-recording', 'order': 8, 'after': ['linux-egl'],
     'shape': 'ICudaDriver/ICudaCapture are handle-first over Handle<nint> records (CudaStream, CudaEvent, CudaGraphicsResource, CudaArray); IGstMedia passes every GstElement* as nint; LinuxCudaContext keeps a context it was handed; DeviceFrame sits behind CudaRecordingFrame.',
     'owners': [['CudaContext', 'cuCtxCreate', 'cuCtxDestroy'],
                ['CudaStream / CudaEvent / CudaRegisteredTexture (classes)', 'cuStreamCreate / cuEventCreate / cuGraphicsGLRegisterImage', 'cuStreamDestroy / cuEventDestroy / cuGraphicsUnregisterResource'],
                ['GstPipeline / GstElement', 'gst_pipeline_new / gst_element_factory_make (+ref_sink)', 'gst_object_unref']],
     'removes': 'CudaRecordingFrame (Handle of DeviceFrame), the Handle<nint> CUDA records as values, nint element parameters on IGstMedia, LinuxCudaContext._context/_storageBytes, GstHardwareEncoder._element.',
     'fit': 'Fits. The GL texture id CUDA registers is an owner-to-owner borrow inside one call (see problems).'},
    {'area': 'linux-audio', 'order': 9, 'after': ['desktop-shared', 'linux-patching'],
     'shape': 'Redirection callbacks hand raw pa_stream*/pa_context*/snd_pcm_t* to PulseEngineRedirection/AlsaEngineRedirection, which key Dictionary<nint, *State> maps; PulseAudio keeps stream handles and write buffers for callers; IPulseAudio passes every Pulse object as nint; IAlsaPcm is handle-first.',
     'owners': [['PulseMainloop / PulseContext / PulseStream (classes)', 'pa_threaded_mainloop_new / pa_context_new / pa_stream_new', 'pa_threaded_mainloop_free / pa_context_unref / pa_stream_unref'],
                ['AlsaPcm (owner object per PCM)', 'snd_pcm_open', 'snd_pcm_close'],
                ['RedirectedPulseStream / RedirectedAlsaPcm', 'the managed stand-in for one intercepted native stream, made when the hook sees it', 'removed from the hook\'s table when the native side frees it']],
     'removes': 'PulseEngineStreamState, AlsaEnginePcmState, PulseClientPlayback behind PulseClientStream, PulseAudio._streamHandles/WriteBuffers, the Dictionary<nint,...> fields, PulseConnection.Mainloop/Context, Handle<nint> AlsaEnginePcm/AlsaPlayback/PulseEngine* as values.',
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
     'removes': 'ClientRenderCallback, ConverterReference (Handle records), Handle<nint> AudioUnitReference/Speech*Reference as values, SpeechRedirection Handle fields.',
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
     'removes': 'GpuDeviceState, GpuTextureState, GpuFenceState, GpuSharedFenceState, GraphicsAdaptersState, SkiaGpuState; AdapterEnumeration, Direct3DDevice, Direct3DTexture, EventQuery, SharedFence, SkiaContext; Handle<nint> Angle*/FenceShare/TextureShare/Direct3D*Pointer as values.',
     'fit': 'Fits. ANGLE needs the D3D device pointer and Skia the GL texture id: owner-to-owner borrows inside one call (see problems).'},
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
     'removes': 'WaveOutStreams Dictionary<nint,...> outside the hook, borrowed COM fields in RenderStream/Redirecting*, BorrowedEvent as a passed value, Handle<nint> WaveOutStream as a value.',
     'fit': 'Mostly: intercepted waveOut handles belong to the browser; the hook keys stand-ins by handle.'},
    {'area': 'cef', 'order': 18, 'after': [],
     'shape': 'CefChromiumRuntime, Client and Application own CEF handlers but are not IDisposable; BrowserHandle keeps a CefBrowser it was handed; ICefRuntimeLoader.CopyAudioPlanes takes a float** as nint.',
     'owners': [['CefChromiumRuntime (IDisposable)', 'Application + Client', 'disposes them'],
                ['BrowserHandle (owner of its CefBrowser reference)', 'takes the browser as [Owned] from OnAfterCreated', 'disposes the proxy'],
                ['CefRuntimeLoader', 'keeps the plane copy private: the audio handler converts float** to spans before calling on', '-']],
     'removes': 'the nint parameter of ICefRuntimeLoader.CopyAudioPlanes; the borrowed BrowserHandle.browser field.',
     'fit': 'Fits; CefGlue objects are reference-counted proxies, so "owner" means disposing the proxy.'},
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
    path = re.sub(r'^file://', '', uri)
    return os.path.relpath(path, repo) if path.startswith('/') else path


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
    """The DN9113 facts of every RID, joined: types by full name, members, references."""

    def __init__(self, rows):
        self.types, self.members, self.refs = {}, [], defaultdict(set)
        for rid, assembly, text, file, line in rows:
            part = text.split('|')
            if part[0] == 'T':
                (_, name, kind, disposable, service, handle_of, handle_kind, handle_native, native_fields, owner, access,
                 interfaces) = part
                self.types.setdefault(name, {
                    'name': name, 'assembly': assembly, 'kind': kind, 'disposable': disposable == '1', 'service': service == '1',
                    'handleOf': None if handle_of == '-' else handle_of, 'handleKind': handle_kind, 'handleNative': handle_native == '1',
                    'nativeFields': int(native_fields), 'owner': owner == 'owner', 'access': access,
                    'interfaces': [i for i in interfaces.split(',') if i], 'at': f'{file}:{line}', 'file': file, 'rids': set()})['rids'].add(rid)
            elif part[0] == 'M':
                _, holder, member, kind, access, static, raw, handles, pinvoke = part
                self.members.append({'rid': rid, 'holder': holder, 'member': member, 'kind': kind, 'access': access,
                                     'static': static == '1', 'raw': raw == '1', 'handles': [h for h in handles.split(',') if h],
                                     'pinvoke': pinvoke == 'pinvoke', 'at': f'{file}:{line}', 'assembly': assembly})
            elif part[0] == 'R':
                _, source, target, files = part
                self.refs[(source, target)].update(f for f in files.split(';') if f)
            else:
                fail(f'cannot read facts: {text}')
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
    text = text.split('(', 1)[0]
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
        'byPattern': {p: sum(1 for i in d if i['pattern'] == p) for p in PATTERNS},
        'byRule': by(lambda i: i['rule']),
        'byArea': by(lambda i: i['area']),
        'bySite': by(lambda i: i['site'] or '-'),
        'byAreaPattern': {a: {p: n for p in PATTERNS if (n := sum(1 for i in d if i['area'] == a and i['pattern'] == p))}
                          for a in AREA_NAMES if any(i['area'] == a for i in d)},
    }


def area_sizes(items, facts):
    """Per area: the types and files the findings sit in, the types that go away (State classes, Handle wrappers), and the
    callers outside those types that reference them or the area's types with findings (from the DN9113 references)."""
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


def handle_first_members(facts):
    """Members whose signature passes a Denice Handle (not seen by DN0113, which reads only raw native values)."""
    seen = {}
    for m in facts.members:
        if m['handles'] and not m['raw']:
            key = (m['holder'], m['member'], m['at'])
            entry = seen.setdefault(key, {**{k: m[k] for k in ('holder', 'member', 'kind', 'access', 'handles', 'at')}, 'os': set()})
            entry['os'].add(RIDS[m['rid']])
    out = []
    for e in seen.values():
        t = facts.types.get(e['holder'])
        e['os'] = sorted(e['os'])
        e['service'] = facts.is_service(t)
        e['managedWrapper'] = sorted(h for h in e['handles'] if re.sub(r'\?$', '', h) in facts.wrappers)
        e['area'] = area_of(e['at'].rsplit(':', 1)[0])
        out.append(e)
    return sorted(out, key=lambda e: (e['area'] or '', e['holder'], e['member']))


REPO = '.'


def main():
    global REPO
    if len(sys.argv) not in (3, 5):
        fail('usage: native-owners.py <sarif-folder> <repo-root> [<compare-folder> <compare-label>]')
    folder, REPO = sys.argv[1], os.path.abspath(os.path.expanduser(sys.argv[2]))
    raw = read(folder, REPO, RULES + ('DN9113',))
    facts = Facts([(rid, a, msg, file, line) for rid, rows in raw.items() for a, rule, msg, file, line in rows if rule == 'DN9113'])
    rows = [(rid, a, rule, msg, file, line) for rid, rs in raw.items() for a, rule, msg, file, line in rs if rule != 'DN9113']
    items, owners, ok = findings_of(rows, facts)
    items.sort(key=lambda i: (i['area'], i['pattern'], i['assembly'], i['class'], i['fileLine'], i['rule'], i['rid']))
    unplaced = [i for i in items if i['holderType'] is None]

    data = {
        'generatedBy': 'design/tools/native-owners.py',
        'rules': {'DN0113': 'native-value confinement', 'DN0114': 'Resource rule', 'DN0115': 'borrow rule', 'DN0117': 'callback hand-off'},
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
        'handleFirstMembers': handle_first_members(facts),
        'owners': owners,
        'callbacksConverted': {'count': len({(c['callback'], c['value'], c['fileLine']) for c in ok}),
                               'byClassification': dict(Counter(c['classification'] for c in
                                                                {(c['callback'], c['value'], c['fileLine']): c for c in ok}.values()))},
        'holderNotResolved': sorted({(i['class'], i['fileLine']) for i in unplaced}),
        'plan': PLAN,
        'items': items,
    }
    for e in data['handleFirstMembers']:
        if e['area'] in data['sizes']:
            s = data['sizes'][e['area']]
            s['handleFirstMembers'] = s.get('handleFirstMembers', 0) + 1
            s['handleFirstInterfaceMembers'] = s.get('handleFirstInterfaceMembers', 0) + (facts.types.get(e['holder'], {}).get('kind') == 'Interface')
    missing = set(data['sizes']) - {p['area'] for p in PLAN}
    if missing:
        fail(f'areas with findings and no plan: {sorted(missing)}')
    if len(sys.argv) == 5:
        other = read(sys.argv[3], REPO, ('DN0113', 'DN0114', 'DN0115'))
        mine = {rid: Counter(rule for _, rule, _, _, _ in rs if rule in ('DN0113', 'DN0114', 'DN0115')) for rid, rs in raw.items()}
        theirs = {rid: Counter(rule for _, rule, _, _, _ in rs) for rid, rs in other.items()}
        key = lambda a, rule, msg, file: (rule, a, msg)
        diff = {}
        for rid in RIDS:
            here = {key(a, rule, msg, file) for a, rule, msg, file, _ in raw[rid] if rule in ('DN0113', 'DN0114', 'DN0115')}
            there = {key(a, rule, msg, file) for a, rule, msg, file, _ in other[rid]}
            diff[RIDS[rid]] = {'onlyHere': sorted(here - there), 'onlyThere': sorted(there - here)}
        data['compare'] = {'label': sys.argv[4], 'notes': COMPARE_NOTES, 'countsHere': {RIDS[r]: dict(c) for r, c in mine.items()},
                           'countsThere': {RIDS[r]: dict(c) for r, c in theirs.items()}, 'differences': diff}
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    json.dump(data, open(OUT, 'w', encoding='utf-8'), indent=1, default=sorted)
    a = data['all']
    print(f"wrote {OUT}: {a['findings']} distinct findings; by pattern {a['byPattern']}; holders not resolved {len(data['holderNotResolved'])}")


if __name__ == '__main__':
    main()
