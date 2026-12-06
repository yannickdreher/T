using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using T.Models;

namespace T.Services;

/// <summary>
/// Finds the shells that come with Windows, Windows PowerShell (powershell.exe) and the Command Prompt
/// (cmd.exe), and the Git Bash of Git for Windows.
/// </summary>
internal static class WindowsShellDetector
{
    /// <summary>What the detection reads from the system; separate so the rules can be tested anywhere.</summary>
    internal sealed record SystemInfo(
        string WindowsDirectory,
        Architecture OsArchitecture,
        bool Is64BitProcess,
        string? EngineVersion,
        string? Engine2Version,
        Version WindowsVersion,
        IReadOnlyList<GitInstallation> GitInstallations,
        Func<string, bool> FileExists);

    /// <summary>A folder Git for Windows may be installed in, with the version its installer registered.</summary>
    internal sealed record GitInstallation(string Directory, string? Version);

    private const string PowerShellPath = @"WindowsPowerShell\v1.0\powershell.exe";
    private const string CommandPromptPath = "cmd.exe";

    // bin\bash.exe sets up the Git environment (PATH, MSYSTEM) and runs the real bash in the console it
    // is given; git-bash.exe would open a window of its own (mintty).
    private const string GitBashPath = @"bin\bash.exe";
    private const string GitBashIconPath = "git-bash.exe";
    private const string GitBashArguments = "--login -i";

    // The toolchain folder of a Git for Windows build tells its architecture.
    private static readonly (string Folder, ShellArchitecture Architecture)[] GitToolchains =
    [
        ("clangarm64", ShellArchitecture.Arm64),
        ("ucrt64", ShellArchitecture.X64),
        ("mingw64", ShellArchitecture.X64),
        ("mingw32", ShellArchitecture.X86)
    ];

    /// <summary>Reads the installations from the file system and the registry.</summary>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<LocalShellProfile> Detect()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);

        return Find(new SystemInfo(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            RuntimeInformation.OSArchitecture,
            Environment.Is64BitProcess,
            ReadEngineVersion(machine, "3"),
            ReadEngineVersion(machine, "1"),
            // .NET reports the real version; the version resource of a system file reads 6.2 in processes
            // without a Windows 10 manifest (such as test hosts).
            Environment.OSVersion.Version,
            FindGitInstallations(machine),
            File.Exists));
    }

    /// <summary>
    /// The folders the Git for Windows installer registered (any folder can be chosen), then the default
    /// folders of installations it does not know, such as portable or copied ones.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static List<GitInstallation> FindGitInstallations(RegistryKey machine)
    {
        var found = new List<GitInstallation>();
        void Add(string? directory, string? version)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            directory = directory.TrimEnd('\\', '/');
            if (found.Any(g => string.Equals(g.Directory, directory, StringComparison.OrdinalIgnoreCase))) return;
            found.Add(new GitInstallation(directory, version));
        }
        void AddRegistered(RegistryKey? root)
        {
            using var key = root?.OpenSubKey(@"SOFTWARE\GitForWindows");
            Add(key?.GetValue("InstallPath") as string, key?.GetValue("CurrentVersion") as string);
        }

        AddRegistered(machine);
        if (Environment.Is64BitOperatingSystem)
        {
            // A 32-bit Git registers itself in the 32-bit view.
            using var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            AddRegistered(machine32);
        }
        // Installed for the current user only.
        AddRegistered(Registry.CurrentUser);

        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var directory = Environment.GetFolderPath(folder);
            if (directory.Length > 0) Add(Path.Combine(directory, "Git"), null);
        }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git"), null);

        // Unregistered copies: the version of git-bash.exe, which Git for Windows stamps with its own.
        return found.Select(g => g.Version is null && File.Exists(Path.Combine(g.Directory, GitBashIconPath))
                ? g with { Version = FileVersionInfo.GetVersionInfo(Path.Combine(g.Directory, GitBashIconPath)).ProductVersion }
                : g)
            .ToList();
    }

    // "3" holds the engine of PowerShell 3.0 to 5.1; "1" holds the 2.0 engine, an optional Windows feature.
    [SupportedOSPlatform("windows")]
    private static string? ReadEngineVersion(RegistryKey machine, string engine)
    {
        using var key = machine.OpenSubKey($@"SOFTWARE\Microsoft\PowerShell\{engine}\PowerShellEngine");
        return key?.GetValue("PowerShellVersion") as string;
    }

    /// <summary>Windows PowerShell, the Command Prompt, then Git Bash; each native architecture before x86.</summary>
    internal static IReadOnlyList<LocalShellProfile> Find(SystemInfo env)
    {
        var profiles = new List<LocalShellProfile>();
        bool is64BitOs = env.OsArchitecture is Architecture.X64 or Architecture.Arm64;
        var native = env.OsArchitecture switch
        {
            Architecture.Arm64 => ShellArchitecture.Arm64,
            Architecture.X86 => ShellArchitecture.X86,
            _ => ShellArchitecture.X64
        };

        // A 32-bit process sees SysWOW64 under the name System32; Sysnative is the real System32.
        var nativeDirectory = Path.Combine(env.WindowsDirectory, is64BitOs && !env.Is64BitProcess ? "Sysnative" : "System32");
        var x86Directory = Path.Combine(env.WindowsDirectory, "SysWOW64");

        void Add(LocalShellKind kind, string relativePath, Version? version)
        {
            var nativePath = Path.Combine(nativeDirectory, relativePath);
            var x86Path = Path.Combine(x86Directory, relativePath);
            if (env.FileExists(nativePath))
                profiles.Add(new LocalShellProfile(kind, nativePath, "", version, native, true));
            if (is64BitOs && env.FileExists(x86Path))
                profiles.Add(new LocalShellProfile(kind, x86Path, "", version, ShellArchitecture.X86, false));
        }

        Add(LocalShellKind.WindowsPowerShell, PowerShellPath, ParseVersion(env.EngineVersion));

        // The 2.0 engine runs from the same powershell.exe; Windows 11 24H2 no longer ships it.
        var powerShell = Path.Combine(nativeDirectory, PowerShellPath);
        if (ParseVersion(env.Engine2Version) is { Major: 2 } version2 && env.FileExists(powerShell))
            profiles.Add(new LocalShellProfile(LocalShellKind.WindowsPowerShell, powerShell, "-Version 2", version2, native, true));

        // cmd.exe has no version of its own: it is that of Windows.
        Add(LocalShellKind.CommandPrompt, CommandPromptPath, env.WindowsVersion);

        var gitBashes = new List<LocalShellProfile>();
        foreach (var git in env.GitInstallations)
        {
            var bash = Path.Combine(git.Directory, GitBashPath);
            if (!env.FileExists(bash)) continue;
            var architecture = GitToolchains
                .Where(t => env.FileExists(Path.Combine(git.Directory, t.Folder, "bin", "git.exe")))
                .Select(t => (ShellArchitecture?)t.Architecture)
                .FirstOrDefault() ?? native;
            var icon = Path.Combine(git.Directory, GitBashIconPath);
            gitBashes.Add(new LocalShellProfile(LocalShellKind.GitBash, bash, GitBashArguments, ParseVersion(git.Version),
                architecture, architecture == native)
            { IconPath = env.FileExists(icon) ? icon : null });
        }
        profiles.AddRange(gitBashes.OrderByDescending(g => g.IsNativeArchitecture));

        return profiles;
    }

    private static Version? ParseVersion(string? text) =>
        Version.TryParse(text, out var version) ? version : null;
}
