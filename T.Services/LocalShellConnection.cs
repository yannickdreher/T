using System.ComponentModel;
using System.Runtime.Versioning;
using System.Text;
using T.Abstractions;
using T.Models;

namespace T.Services;

/// <summary>A console program on this computer, shown in a terminal tab through a pseudo console.</summary>
[SupportedOSPlatform("windows")]
internal sealed class LocalShellConnection(string displayName, string commandLine, string? workingDirectory, uint columns, uint rows)
    : ITerminalConnection
{
    private readonly Lock _gate = new();
    private Running? _running;
    private short _columns = ClampSize(columns);
    private short _rows = ClampSize(rows);
    private bool _disposed;

    public event Action<string>? ShellDataReceived;
    public event Action<ConnectionStatus, string?>? StatusChanged;

    public bool IsConnected => Volatile.Read(ref _running) is not null;

    /// <summary>The program behind one start; a restart gets a new one, so late events of the old one are dropped.</summary>
    private sealed class Running(PseudoConsole console) : IDisposable
    {
        public PseudoConsole Console { get; } = console;
        public RegisteredWaitHandle? ExitWait { get; set; }

        /// <summary>Ended on request (disconnect, restart): no error, whatever the exit code.</summary>
        public volatile bool Stopping;

        public void Dispose()
        {
            ExitWait?.Unregister(null);
            Console.Dispose();
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop(Detach());
        StatusChanged?.Invoke(ConnectionStatus.Connecting, null);

        PseudoConsole console;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            console = await Task.Run(() => PseudoConsole.Start(commandLine, workingDirectory, _columns, _rows), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            StatusChanged?.Invoke(ConnectionStatus.Disconnected, null);
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or System.Runtime.InteropServices.COMException or IOException)
        {
            StatusChanged?.Invoke(ConnectionStatus.Disconnected, $"{displayName} could not be started: {ex.Message}");
            return;
        }

        var running = new Running(console);
        lock (_gate)
        {
            if (_disposed)
            {
                running.Dispose();
                return;
            }
            _running = running;
            // Size changes while the program started.
            console.Resize(_columns, _rows);
        }

        StatusChanged?.Invoke(ConnectionStatus.Connected, null);

        // The output only ends when the console is closed, not when the program exits.
        try
        {
            running.ExitWait = ThreadPool.RegisterWaitForSingleObject(console.Exited, (_, _) => console.Close(), null,
                Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (ObjectDisposedException)
        {
            return; // Disposed meanwhile.
        }
        new Thread(() => ReadOutput(running)) { IsBackground = true, Name = "Local shell output" }.Start();
    }

    private void ReadOutput(Running running)
    {
        var decoder = new UTF8Encoding(false).GetDecoder(); // keeps partial multi-byte sequences between reads
        var bytes = new byte[16 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        try
        {
            int read;
            while ((read = running.Console.Output.Read(bytes, 0, bytes.Length)) > 0)
            {
                int count = decoder.GetChars(bytes, 0, read, chars, 0);
                if (count > 0 && ReferenceEquals(Volatile.Read(ref _running), running))
                    ShellDataReceived?.Invoke(new string(chars, 0, count));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The pipe broke: the console is gone.
        }

        OnEnded(running);
    }

    private void OnEnded(Running running)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_running, running))
            {
                // Replaced or disposed: whoever detached it reports the state.
                running.Dispose();
                return;
            }
            _running = null;
        }

        string? error = null;
        if (!running.Stopping && running.Console.TryGetExitCode(out var exitCode) && exitCode != 0)
            error = $"{displayName} ended with exit code {exitCode}.";
        running.Dispose();
        StatusChanged?.Invoke(ConnectionStatus.Disconnected, error);
    }

    /// <summary>Ends the program; the tab is told when its last output has been read.</summary>
    public void Disconnect()
    {
        var running = Volatile.Read(ref _running);
        if (running is null) return;
        running.Stopping = true;
        StatusChanged?.Invoke(ConnectionStatus.Disconnecting, null);
        // Closing may wait until the output is read: never on the caller's (UI) thread.
        _ = Task.Run(running.Console.Close);
    }

    public void SendInput(string input)
    {
        var running = Volatile.Read(ref _running);
        if (running is null || string.IsNullOrEmpty(input)) return;
        try
        {
            running.Console.Input.Write(Encoding.UTF8.GetBytes(input));
            running.Console.Input.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The program is ending; its end is reported by the output reader.
        }
    }

    public void ResizeTerminal(uint columns, uint rows, uint pixelWidth, uint pixelHeight)
    {
        lock (_gate)
        {
            _columns = ClampSize(columns);
            _rows = ClampSize(rows);
            _running?.Console.Resize(_columns, _rows);
        }
    }

    private Running? Detach()
    {
        lock (_gate)
        {
            var running = _running;
            _running = null;
            return running;
        }
    }

    private static void Stop(Running? running)
    {
        if (running is null) return;
        running.Stopping = true;
        _ = Task.Run(running.Dispose);
    }

    private static short ClampSize(uint value) => (short)Math.Clamp(value, 1u, (uint)short.MaxValue);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop(Detach());
    }
}
