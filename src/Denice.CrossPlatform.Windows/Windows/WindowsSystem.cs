// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// The Windows <see cref="IPlatformSystem"/>: the one owner of the system-information calls. It reads the machine model as
/// the SMBIOS system product name from the raw SMBIOS firmware table (<c>GetSystemFirmwareTable('RSMB')</c>); the OS
/// build, update revision, release and product type, and the processor's name and vendor, from the registry
/// (<c>RegGetValueW</c>); the machine's own architecture from <c>IsWow64Process2</c>; and the cores, threads and kinds
/// of core from <c>GetLogicalProcessorInformationEx</c>. It is <c>internal</c> with a <c>private</c> constructor and
/// handed out only as its interface.
/// </summary>
internal sealed partial class WindowsSystem : IPlatformSystem
{
    // 'RSMB', the raw SMBIOS firmware table provider.
    private const uint RawSmbiosProvider = 0x52534D42;

    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string ProductOptionsKey = @"SYSTEM\CurrentControlSet\Control\ProductOptions";
    private const string ProcessorKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";

    // The RegGetValueW type filters (RRF_RT_REG_SZ, RRF_RT_REG_DWORD) and ERROR_FILE_NOT_FOUND, the status of an absent value.
    private const uint RegistryString = 0x00000002;
    private const uint RegistryDoubleWord = 0x00000010;
    private const int ErrorFileNotFound = 2;

    // HKEY_LOCAL_MACHINE, ((HKEY)(ULONG_PTR)((LONG)0x80000002)): sign-extended on 64-bit Windows.
    private static readonly nint LocalMachine = unchecked((int)0x80000002);

    // The current process's pseudo handle, (HANDLE)-1, which GetCurrentProcess returns.
    private static readonly nint CurrentProcess = -1;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private WindowsSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel()
    {
        uint size = GetSystemFirmwareTable(RawSmbiosProvider, 0, null, 0);
        if (size == 0)
        {
            return null;
        }

        byte[] table = new byte[size];
        uint written = GetSystemFirmwareTable(RawSmbiosProvider, 0, table, size);
        return written == 0 || written > size ? null : SmbiosTable.ReadSystemProductName(table.AsSpan(0, (int)written));
    }

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem()
    {
        MachineFact<string> build = RegistryText(CurrentVersionKey, "CurrentBuild");
        return new OperatingSystemReading(
            OperatingSystemType.Windows,
            MachineReads.NotApplicable<string>(),
            RegistryText(ProductOptionsKey, "ProductType"),
            RegistryText(CurrentVersionKey, "DisplayVersion"),
            MachineReads.NotApplicable<string>(),
            build,
            RegistryNumber(CurrentVersionKey, "UBR"),
            build);
    }

    /// <inheritdoc />
    public ProcessorReading ReadProcessor()
    {
        CoreCounts counts = ReadCores();
        return new ProcessorReading(
            ReadNativeMachine(),
            RegistryText(ProcessorKey, "VendorIdentifier"),
            RegistryText(ProcessorKey, "ProcessorNameString"),
            counts.PhysicalCores,
            counts.LogicalThreads,
            counts.CoresByClass);
    }

    /// <summary>Creates the Windows system information.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => new WindowsSystem();

    /// <summary>
    /// Reads a text (<c>REG_SZ</c>) value under <c>HKEY_LOCAL_MACHINE</c>: the first call measures, the second reads; the
    /// text is NUL-terminated.
    /// </summary>
    /// <param name="key">The subkey's path.</param>
    /// <param name="name">The value's name.</param>
    /// <returns>The trimmed text, or Unknown with the reason there is none (an absent value names itself).</returns>
    internal static MachineFact<string> RegistryText(string key, string name)
    {
        uint length = 0;
        int status = RegGetValue(LocalMachine, key, name, RegistryString, out _, null, ref length);
        if (status != 0)
        {
            return MachineReads.Unknown<string>(RegistryFailed(key, name, status));
        }

        byte[] data = new byte[length];
        status = RegGetValue(LocalMachine, key, name, RegistryString, out _, data, ref length);
        return status == 0
            ? MachineReads.Text(Encoding.Unicode.GetString(data, 0, (int)length).TrimEnd('\0'), $"The registry value {key}\\{name} is empty.")
            : MachineReads.Unknown<string>(RegistryFailed(key, name, status));
    }

    /// <summary>Reads a number (<c>REG_DWORD</c>) value under <c>HKEY_LOCAL_MACHINE</c>.</summary>
    /// <param name="key">The subkey's path.</param>
    /// <param name="name">The value's name.</param>
    /// <returns>The number, or Unknown with the reason there is none (an absent value names itself).</returns>
    internal static MachineFact<int> RegistryNumber(string key, string name)
    {
        byte[] data = new byte[sizeof(uint)];
        uint length = (uint)data.Length;
        int status = RegGetValue(LocalMachine, key, name, RegistryDoubleWord, out _, data, ref length);
        return status == 0
            ? new MachineFact<int>(BitConverter.ToInt32(data))
            : MachineReads.Unknown<int>(RegistryFailed(key, name, status));
    }

    // The machine's own type (IMAGE_FILE_MACHINE_*), as hexadecimal: what the hardware is, whatever Denice runs as.
    private static MachineFact<string> ReadNativeMachine()
    {
        try
        {
            return IsWow64Process2(CurrentProcess, out _, out ushort nativeMachine)
                ? new MachineFact<string>(string.Create(CultureInfo.InvariantCulture, $"0x{nativeMachine:X4}"))
                : MachineReads.Unknown<string>(Failed("IsWow64Process2", Marshal.GetLastPInvokeError()));
        }
        catch (EntryPointNotFoundException)
        {
            return MachineReads.Unknown<string>("This Windows has no IsWow64Process2 (it came with Windows 10 version 1709).");
        }
    }

    // Every physical core with its EfficiencyClass and its logical processors: the first call measures, the second reads.
    private static CoreCounts ReadCores()
    {
        uint length = 0;
        _ = GetLogicalProcessorInformationEx(ProcessorCoreRecords.RelationProcessorCore, null, ref length);
        byte[] records = new byte[length];
        if (length == 0 || !GetLogicalProcessorInformationEx(ProcessorCoreRecords.RelationProcessorCore, records, ref length))
        {
            return CoreCounts.Unknown(Failed("GetLogicalProcessorInformationEx", Marshal.GetLastPInvokeError()));
        }

        return ProcessorCoreRecords.ReadCores(records.AsSpan(0, (int)length)) is { } cores
            ? CoreCounts.FromCores([.. cores])
            : CoreCounts.Unknown("GetLogicalProcessorInformationEx returned records Denice cannot read.");
    }

    private static string RegistryFailed(string key, string name, int status) => status == ErrorFileNotFound
        ? $"The registry has no {key}\\{name} value."
        : string.Create(CultureInfo.InvariantCulture, $"The registry value {key}\\{name} could not be read (error {status}).");

    private static string Failed(string call, int error) =>
        string.Create(CultureInfo.InvariantCulture, $"{call} failed (error {error}).");

    /// <summary>
    /// Copies a firmware table (<c>GetSystemFirmwareTable</c>); used for the raw SMBIOS table (<c>'RSMB'</c>) that holds
    /// the system product name. With a <see langword="null"/> buffer it returns the size the table needs.
    /// </summary>
    /// <param name="firmwareTableProviderSignature">The provider, for example <c>'RSMB'</c>.</param>
    /// <param name="firmwareTableId">The table identifier; zero for the raw SMBIOS table.</param>
    /// <param name="firmwareTableBuffer">The buffer, or <see langword="null"/> to measure.</param>
    /// <param name="bufferSize">The buffer's byte length.</param>
    /// <returns>The bytes written, the bytes needed when the buffer is too small, or zero on failure.</returns>
    [LibraryImport("kernel32.dll", EntryPoint = "GetSystemFirmwareTable", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId, [Out] byte[]? firmwareTableBuffer, uint bufferSize);

    /// <summary>
    /// Reads a registry value (<c>RegGetValueW</c>). With a <see langword="null"/> buffer it stores the value's size in
    /// <paramref name="dataLength"/>; otherwise it copies the value and stores the bytes written.
    /// </summary>
    /// <param name="key">An open key, such as <c>HKEY_LOCAL_MACHINE</c>.</param>
    /// <param name="subKey">The subkey's path under <paramref name="key"/>.</param>
    /// <param name="valueName">The value's name.</param>
    /// <param name="flags">The value types accepted (<c>RRF_RT_*</c>).</param>
    /// <param name="type">The value's type on return.</param>
    /// <param name="data">The buffer, or <see langword="null"/> to measure.</param>
    /// <param name="dataLength">The buffer's byte length on entry; the value's on return.</param>
    /// <returns>Zero on success, or a Win32 error code.</returns>
    [LibraryImport("advapi32.dll", EntryPoint = "RegGetValueW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int RegGetValue(nint key, string subKey, string valueName, uint flags, out uint type, [Out] byte[]? data, ref uint dataLength);

    /// <summary>
    /// Gets a process's own machine type and the machine's native type (<c>IsWow64Process2</c>); the native type is the
    /// hardware's, whether or not the process runs emulated.
    /// </summary>
    /// <param name="process">The process, such as the current process's pseudo handle.</param>
    /// <param name="processMachine">The process's machine type, or zero when it is not a WOW64 process.</param>
    /// <param name="nativeMachine">The native machine type (<c>IMAGE_FILE_MACHINE_*</c>).</param>
    /// <returns><see langword="true"/> on success; otherwise the last Win32 error is set.</returns>
    [LibraryImport("kernel32.dll", EntryPoint = "IsWow64Process2", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWow64Process2(nint process, out ushort processMachine, out ushort nativeMachine);

    /// <summary>
    /// Copies the processor relationship records (<c>GetLogicalProcessorInformationEx</c>). With a
    /// <see langword="null"/> buffer it fails with <c>ERROR_INSUFFICIENT_BUFFER</c> and stores the size the records need.
    /// </summary>
    /// <param name="relationship">The relationship, such as <c>RelationProcessorCore</c>.</param>
    /// <param name="buffer">The buffer, or <see langword="null"/> to measure.</param>
    /// <param name="returnedLength">The buffer's byte length on entry; the records' on return.</param>
    /// <returns><see langword="true"/> on success; otherwise the last Win32 error is set.</returns>
    [LibraryImport("kernel32.dll", EntryPoint = "GetLogicalProcessorInformationEx", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref uint returnedLength);
}
