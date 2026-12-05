// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Reading the Windows machine model from a raw SMBIOS table: the System Information structure's product name, found past
/// other structures, and the tables that have none; and the platform's own read of the machine's real table.
/// </summary>
public sealed class SmbiosTableTests
{
    // Not hardware: every Windows machine, a hosted runner's virtual machine included, publishes its SMBIOS table.
    [Fact]
    public void ThePlatformReportsTheMachineModelFromTheFirmwareTable()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<IPlatformSystem>().GetMachineModel().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TheProductNameIsTheSystemInformationStringItNames()
    {
        byte[] raw = Table(
            Structure(0, [0, 0, 0, 0], "Vendor", "1.0"),
            Structure(1, [1, 2, 0, 0], "Maker Inc.", "Model X 2024"),
            Structure(127, [], null));

        SmbiosTable.ReadSystemProductName(raw).Should().Be("Model X 2024");
    }

    [Fact]
    public void AStructureWithNoStringsIsSkipped()
    {
        byte[] raw = Table(Structure(4, [0, 0], null), Structure(1, [0, 1, 0, 0], "Surface Laptop"));

        SmbiosTable.ReadSystemProductName(raw).Should().Be("Surface Laptop");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void AProductNameNumberWithNoStringIsNoModel(byte number)
    {
        byte[] raw = Table(Structure(1, [1, number, 0, 0], "Maker Inc."));

        SmbiosTable.ReadSystemProductName(raw).Should().BeNull();
    }

    [Fact]
    public void ATableWithoutSystemInformationOrTooShortHasNoModel()
    {
        SmbiosTable.ReadSystemProductName(Table(Structure(127, [], null))).Should().BeNull();
        SmbiosTable.ReadSystemProductName([1, 2, 3]).Should().BeNull();
        SmbiosTable.ReadSystemProductName(Table([2, 3, 0, 0])).Should().BeNull("a formatted area shorter than its header is malformed");
    }

    // The 8-byte RawSMBIOSData header, then the structures.
    private static byte[] Table(params byte[][] structures)
    {
        byte[] body = structures.SelectMany(structure => structure).ToArray();
        byte[] header = [0, 3, 4, 0, .. BitConverter.GetBytes((uint)body.Length)];
        return [.. header, .. body];
    }

    // Type, formatted length (header plus fields), handle 0, the fields, then the strings and the extra NUL.
    private static byte[] Structure(byte type, byte[] fields, params string?[]? strings)
    {
        List<byte> bytes = [type, (byte)(4 + fields.Length), 0, 0, .. fields];
        string[] text = strings?.OfType<string>().ToArray() ?? [];
        foreach (string value in text)
        {
            bytes.AddRange(Encoding.ASCII.GetBytes(value));
            bytes.Add(0);
        }

        if (text.Length == 0)
        {
            bytes.Add(0);
        }

        bytes.Add(0);
        return [.. bytes];
    }
}
