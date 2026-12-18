// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// The Windows <see cref="IPlatformSystem"/>: it makes the system facts from what the system-information owner in the native
/// library (<see cref="ISystemInformation"/>) reads. It reads the machine model as
/// the SMBIOS system product name from the raw SMBIOS firmware table (<c>GetSystemFirmwareTable('RSMB')</c>); the OS
/// build, update revision, release and product type, and the processor's name and vendor, from the registry
/// (<c>RegGetValueW</c>); the machine's own architecture from <c>IsWow64Process2</c>; and the cores, threads and kinds
/// of core from <c>GetLogicalProcessorInformationEx</c>. It is made only in the assembly's Register method and handed out
/// only as its interface.
/// </summary>
internal sealed class WindowsSystem : IPlatformSystem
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

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsSystem"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal WindowsSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel()
    {
        byte[]? table = ServiceLookup.Get<ISystemInformation>().ReadFirmwareTable(RawSmbiosProvider);
        return table is null ? null : SmbiosTable.ReadSystemProductName(table);
    }

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem()
    {
        MachineFact<string> build = RegistryText(CurrentVersionKey, "CurrentBuild");
        return new OperatingSystemReading(
            OperatingSystemType.Windows,
            MachineFact.NotApplicable<string>(),
            RegistryText(ProductOptionsKey, "ProductType"),
            RegistryText(CurrentVersionKey, "DisplayVersion"),
            MachineFact.NotApplicable<string>(),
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
        int status = ServiceLookup.Get<ISystemInformation>().ReadLocalMachineValue(key, name, RegistryString, null, ref length);
        if (status != 0)
        {
            return MachineFact.Unknown<string>(RegistryFailed(key, name, status));
        }

        byte[] data = new byte[length];
        status = ServiceLookup.Get<ISystemInformation>().ReadLocalMachineValue(key, name, RegistryString, data, ref length);
        return status == 0
            ? MachineFact.Text(Encoding.Unicode.GetString(data, 0, (int)length).TrimEnd('\0'), $"The registry value {key}\\{name} is empty.")
            : MachineFact.Unknown<string>(RegistryFailed(key, name, status));
    }

    /// <summary>Reads a number (<c>REG_DWORD</c>) value under <c>HKEY_LOCAL_MACHINE</c>.</summary>
    /// <param name="key">The subkey's path.</param>
    /// <param name="name">The value's name.</param>
    /// <returns>The number, or Unknown with the reason there is none (an absent value names itself).</returns>
    internal static MachineFact<int> RegistryNumber(string key, string name)
    {
        byte[] data = new byte[sizeof(uint)];
        uint length = (uint)data.Length;
        int status = ServiceLookup.Get<ISystemInformation>().ReadLocalMachineValue(key, name, RegistryDoubleWord, data, ref length);
        return status == 0
            ? new MachineFact<int>(BitConverter.ToInt32(data))
            : MachineFact.Unknown<int>(RegistryFailed(key, name, status));
    }

    // The machine's own type (IMAGE_FILE_MACHINE_*), as hexadecimal: what the hardware is, whatever Denice runs as.
    private static MachineFact<string> ReadNativeMachine()
    {
        try
        {
            return ServiceLookup.Get<ISystemInformation>().TryReadNativeMachine(out ushort nativeMachine, out int error)
                ? new MachineFact<string>(string.Create(CultureInfo.InvariantCulture, $"0x{nativeMachine:X4}"))
                : MachineFact.Unknown<string>(Failed("IsWow64Process2", error));
        }
        catch (EntryPointNotFoundException)
        {
            return MachineFact.Unknown<string>("This Windows has no IsWow64Process2 (it came with Windows 10 version 1709).");
        }
    }

    // Every physical core with its EfficiencyClass and its logical processors: the first call measures, the second reads.
    private static CoreCounts ReadCores()
    {
        byte[]? records = ServiceLookup.Get<ISystemInformation>().ReadProcessorRecords(ProcessorCoreRecords.RelationProcessorCore, out int error);
        if (records is null)
        {
            return CoreCounts.Unknown(Failed("GetLogicalProcessorInformationEx", error));
        }

        return ProcessorCoreRecords.ReadCores(records) is { } cores
            ? CoreCounts.FromCores([.. cores])
            : CoreCounts.Unknown("GetLogicalProcessorInformationEx returned records Denice cannot read.");
    }

    private static string RegistryFailed(string key, string name, int status) => status == ErrorFileNotFound
        ? $"The registry has no {key}\\{name} value."
        : string.Create(CultureInfo.InvariantCulture, $"The registry value {key}\\{name} could not be read (error {status}).");

    private static string Failed(string call, int error) =>
        string.Create(CultureInfo.InvariantCulture, $"{call} failed (error {error}).");
}
