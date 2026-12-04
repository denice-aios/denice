// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Posix;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux machine model over a fake file system built by SystemServicesBuilder: the DMI product name, trimmed, and no
/// model when the file is absent, empty or unreadable.
/// </summary>
public sealed class LinuxSystemTests
{
    [Fact]
    public void TheDmiProductNameIsTheMachineModelTrimmed() =>
        Model(DmiFile("  ThinkPad X1 Carbon Gen 11 \n")).Should().Be("ThinkPad X1 Carbon Gen 11");

    [Fact]
    public void NoDmiProductNameFileIsNoModel() => Model(_ => { }).Should().BeNull();

    [Fact]
    public void AnEmptyDmiProductNameIsNoModel() => Model(DmiFile(" \n")).Should().BeNull();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnreadableDmiProductNameIsNoModel(bool denied) =>
        Model(builder => builder.OnFileSystem().Handle(LinuxSystem.ProductNamePath, (operation, passThrough) => operation switch
        {
            FileSystemOperation.Exists => true,
            FileSystemOperation.ReadAllText when denied => throw new UnauthorizedAccessException("Permission denied."),
            FileSystemOperation.ReadAllText => throw new IOException("Input/output error."),
            _ => passThrough(),
        })).Should().BeNull();

    // The DMI file exists with the given text.
    private static Action<SystemServicesBuilder> DmiFile(string text) =>
        builder => builder.OnFileSystem().Handle(LinuxSystem.ProductNamePath, (operation, passThrough) => operation switch
        {
            FileSystemOperation.Exists => true,
            FileSystemOperation.ReadAllText => text,
            _ => passThrough(),
        });

    private static string? Model(Action<SystemServicesBuilder> arrange)
    {
        SystemServicesBuilder builder = SystemServicesBuilder.Fake();
        arrange(builder);
        IPlatformSystem system = LinuxSystem.Create(new SystemFiles(builder.Build().FileSystem.GetFileReader()));
        return system.GetMachineModel();
    }
}
