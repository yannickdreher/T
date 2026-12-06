using T.Models;

namespace T.Abstractions;

/// <summary>The interactive shell behind a terminal tab: an SSH connection or a local console program.</summary>
public interface ITerminalConnection : IDisposable
{
    bool IsConnected { get; }

    /// <summary>Decoded shell output (UTF-8 sequences are never split across events).</summary>
    event Action<string>? ShellDataReceived;

    /// <summary>
    /// Connection state changes. The string is an error description when the
    /// connection ended because of a failure, and <see langword="null"/> when it
    /// ended normally (user disconnect, shell exited, connect canceled).
    /// </summary>
    event Action<ConnectionStatus, string?>? StatusChanged;

    /// <summary>Starts the shell; when it runs already, it is replaced by a new one.</summary>
    Task ConnectAsync(CancellationToken cancellationToken = default);
    void Disconnect();
    void SendInput(string input);
    void ResizeTerminal(uint columns, uint rows, uint pixelWidth, uint pixelHeight);
}
