// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Numerics;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// Reads the physical cores from the records <c>GetLogicalProcessorInformationEx(RelationProcessorCore)</c> returns:
/// back-to-back <c>SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX</c> records, each a relationship (4 bytes), its own size
/// (4 bytes), then a <c>PROCESSOR_RELATIONSHIP</c>: flags (1 byte), the core's <c>EfficiencyClass</c> (1 byte, higher is
/// a higher-performance core; zero on a machine with one kind), 20 reserved bytes, the group count (2 bytes), then one
/// 16-byte <c>GROUP_AFFINITY</c> per group, whose 8-byte mask has one bit per logical processor of the core (64-bit
/// Windows, the only Windows Denice runs on).
/// </summary>
internal static class ProcessorCoreRecords
{
    /// <summary>The <c>RelationProcessorCore</c> relationship: one record per physical core.</summary>
    internal const int RelationProcessorCore = 0;

    private const int SizeOffset = 4;
    private const int EfficiencyClassOffset = 9;
    private const int GroupCountOffset = 30;
    private const int GroupMasksOffset = 32;
    private const int GroupAffinityLength = 16;

    /// <summary>Reads every physical core.</summary>
    /// <param name="records">The records, as the call wrote them.</param>
    /// <returns>Each physical core with its kind and its logical processors, or <see langword="null"/> when the records
    /// are malformed.</returns>
    internal static IReadOnlyList<ProcessorCore>? ReadCores(ReadOnlySpan<byte> records)
    {
        List<ProcessorCore> cores = [];
        int position = 0;
        while (position < records.Length)
        {
            if (records.Length - position < GroupMasksOffset)
            {
                return null;
            }

            ReadOnlySpan<byte> record = records[position..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(record[SizeOffset..]);
            int groups = BinaryPrimitives.ReadUInt16LittleEndian(record[GroupCountOffset..]);
            if (size < (uint)(GroupMasksOffset + (groups * GroupAffinityLength)) || size > (uint)record.Length)
            {
                return null;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(record) == RelationProcessorCore)
            {
                int threads = 0;
                for (int group = 0; group < groups; group++)
                {
                    threads += BitOperations.PopCount(BinaryPrimitives.ReadUInt64LittleEndian(record[(GroupMasksOffset + (group * GroupAffinityLength))..]));
                }

                cores.Add(new ProcessorCore(record[EfficiencyClassOffset], threads));
            }

            position += (int)size;
        }

        return cores;
    }
}
