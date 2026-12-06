using T.Models;

namespace T.Abstractions;

/// <summary>Finds console programs on this computer and runs them in a terminal or an elevated window.</summary>
public interface ILocalShellService
{
    /// <summary>
    /// This process runs with administrator rights: a shell opened in a tab is elevated too, so it
    /// needs no separate window.
    /// </summary>
    bool IsElevated { get; }

    /// <summary>The installed shells, native architecture first. Empty on systems without them.</summary>
    Task<IReadOnlyList<LocalShellProfile>> DetectShellsAsync();

    /// <summary>Creates the connection of a terminal tab; <see cref="ITerminalConnection.ConnectAsync"/> starts it.</summary>
    ITerminalConnection Create(LocalShellProfile profile, uint columns, uint rows);

    /// <summary>
    /// Starts the shell with administrator rights in its own console window (after the UAC prompt).
    /// Returns <see langword="false"/> when the user declined the prompt.
    /// </summary>
    bool StartElevated(LocalShellProfile profile);

    /// <summary>The program's icon, as Explorer shows it, at about <paramref name="size"/> pixels; null when it has none.</summary>
    Task<ShellIcon?> GetIconAsync(LocalShellProfile profile, int size);
}
