// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// Where Chromium's graphics process announces itself to Denice when Chromium's graphics run as their own process
/// (status engineering design S4: "announce: I am the GPU process, pid N"). Opening it listens on a loopback port, on a thread of its own, and makes
/// the run's secret; the browser passes both to each graphics process Chromium starts, as the switch
/// <c>--denice-announce=&lt;port&gt;:&lt;secret&gt;</c>. The browser helper, running as that process, connects and sends
/// one line, <c>&lt;secret&gt; &lt;pid&gt;</c>; a line with the run's secret hands the process to the
/// <see cref="GraphicsProcessReporter"/>, and any other is refused with one line on standard error. Closing it stops
/// listening and stops the reporter watching. Thread-safe. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsAnnouncements : IDisposable
{
    /// <summary>The switch the browser adds to each graphics process's command line (the browser helper reads it).</summary>
    internal const string Switch = "denice-announce";

    /// <summary>The longest announcement read: a secret of 32 characters, a space, a process id and the line's end.</summary>
    internal const int MostBytes = 64;

    private readonly Lock _gate = new();
    private Socket? _listener;
    private Socket? _connection;
    private Task? _accepting;
    private string _secret = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsAnnouncements"/> class, not listening. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal GraphicsAnnouncements()
    {
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <summary>Reads an announcement: the run's secret, one space, and a process id greater than zero.</summary>
    /// <param name="line">The line as sent, its end included.</param>
    /// <param name="secret">The run's secret.</param>
    /// <returns>The process id, or <see langword="null"/> when the line is not an announcement with the secret.</returns>
    internal static int? ProcessIdIn(string line, string secret)
    {
        string[] parts = line.TrimEnd('\n').Split(' ');
        return parts.Length == 2
            && string.Equals(parts[0], secret, StringComparison.Ordinal)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int processId)
            && processId > 0
            ? processId
            : null;
    }

    /// <summary>Listens on a loopback port for the graphics process's announcements, on a thread of its own.</summary>
    /// <returns>The switch's value, <c>&lt;port&gt;:&lt;secret&gt;</c>.</returns>
    /// <exception cref="InvalidOperationException">It is already listening.</exception>
    internal string Open()
    {
        lock (_gate)
        {
            if (_listener is not null)
            {
                throw new InvalidOperationException("Chromium's graphics announcements are already open.");
            }

            var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                listener.Listen();
            }
            catch
            {
                listener.Dispose();
                throw;
            }

            _listener = listener;
            _secret = ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N");
            _accepting = Task.Factory.StartNew(Accept, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return string.Create(CultureInfo.InvariantCulture, $"{((IPEndPoint)listener.LocalEndPoint!).Port}:{_secret}");
        }
    }

    /// <summary>
    /// Stops listening: the listener and any connection being read are closed, the listening thread has ended when it
    /// returns, and the reporter stops watching; nothing more is announced.
    /// </summary>
    internal void Close()
    {
        Task? accepting;
        lock (_gate)
        {
            _listener?.Dispose();
            _listener = null;
            _connection?.Dispose();
            _connection = null;
            accepting = _accepting;
            _accepting = null;
        }

        accepting?.GetAwaiter().GetResult();
        ServiceLookup.Get<GraphicsProcessReporter>().Stop();
    }

    // The listening thread: accepts each connection and reads its line until the listener is closed.
    private void Accept()
    {
        while (Listener() is { } listener)
        {
            try
            {
                Read(Connected(listener.Accept()));
            }
            catch (Exception closed) when (closed is ObjectDisposedException or SocketException && Listener() is null)
            {
                return;
            }
            catch (SocketException error)
            {
                ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE could not read an announcement of Chromium's graphics process: {error.Message}");
            }
            finally
            {
                Disconnected();
            }
        }
    }

    private Socket? Listener()
    {
        lock (_gate)
        {
            return _listener;
        }
    }

    // The connection being read, kept so closing ends its read.
    private Socket Connected(Socket connection)
    {
        lock (_gate)
        {
            if (_listener is null)
            {
                connection.Dispose();
                throw new ObjectDisposedException(nameof(GraphicsAnnouncements));
            }

            _connection = connection;
            return connection;
        }
    }

    private void Disconnected()
    {
        lock (_gate)
        {
            _connection?.Dispose();
            _connection = null;
        }
    }

    // Reads the connection's line, at most MostBytes, and hands an announced process to the reporter.
    private void Read(Socket connection)
    {
        byte[] buffer = new byte[MostBytes];
        int length = 0;
        while (length < buffer.Length && Array.IndexOf(buffer, (byte)'\n', 0, length) < 0)
        {
            int read = connection.Receive(buffer, length, buffer.Length - length, SocketFlags.None);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        if (ProcessIdIn(Encoding.ASCII.GetString(buffer, 0, length), _secret) is { } processId)
        {
            _ = ServiceLookup.Get<GraphicsProcessReporter>().Announced(processId);
        }
        else
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine("DENICE refused an announcement that is not from Chromium's graphics process.");
        }
    }
}
