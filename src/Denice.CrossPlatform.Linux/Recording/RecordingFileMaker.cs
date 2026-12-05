// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// Creates the recording's destination exclusively (never replacing an existing entry) and returns its seekable descriptor;
/// throws <see cref="IOException"/> when it cannot. Registered in <see cref="Registration.Register"/> as
/// <see cref="Posix.LinuxPosixVariant.CreateRecordingFile"/>, so a test fakes the destination on its layer.
/// </summary>
/// <param name="path">The destination path.</param>
/// <returns>The owned descriptor.</returns>
internal delegate SafeFileHandle RecordingFileMaker(string path);
