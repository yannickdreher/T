using System.ComponentModel;
using System.Diagnostics;
using T.Abstractions;
using T.Models;

namespace T.Services;

/// <summary>Local console programs (Windows PowerShell, Command Prompt, Git Bash) in terminal tabs and elevated windows.</summary>
public sealed class LocalShellService : ILocalShellService
{
    // Windows: "The operation was canceled by the user." (the UAC prompt was declined)
    private const int ErrorCancelled = 1223;

    public bool IsElevated => OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess;

    public Task<IReadOnlyList<LocalShellProfile>> DetectShellsAsync() =>
        OperatingSystem.IsWindows()
            ? Task.Run(WindowsShellDetector.Detect)
            : Task.FromResult<IReadOnlyList<LocalShellProfile>>([]);

    public ITerminalConnection Create(LocalShellProfile profile, uint columns, uint rows)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Local shells are available on Windows only.");
        return new LocalShellConnection(profile.Name, CommandLine(profile), UserProfileDirectory, columns, rows);
    }

    public bool StartElevated(LocalShellProfile profile)
    {
        // A pseudo console cannot host an elevated program for a process without those rights:
        // the elevated shell gets a console window of its own, as in Windows Terminal.
        var startInfo = new ProcessStartInfo(profile.ExecutablePath, profile.Arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = UserProfileDirectory
        };
        try
        {
            using var process = Process.Start(startInfo);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }

    public Task<ShellIcon?> GetIconAsync(LocalShellProfile profile, int size) =>
        Task.Run(() => OperatingSystem.IsWindows() ? ShellIconExtractor.Extract(profile.IconPath ?? profile.ExecutablePath, size) : null);

    internal static string CommandLine(LocalShellProfile profile) =>
        string.IsNullOrWhiteSpace(profile.Arguments)
            ? $"\"{profile.ExecutablePath}\""
            : $"\"{profile.ExecutablePath}\" {profile.Arguments}";

    private static string UserProfileDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
