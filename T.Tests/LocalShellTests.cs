using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using T.Models;
using T.Services;

namespace T.Tests;

public sealed class LocalShellTests
{
    private const string Windows = @"C:\Windows";
    private static readonly string Native = Path.Combine(Windows, "System32", @"WindowsPowerShell\v1.0\powershell.exe");
    private static readonly string Wow64 = Path.Combine(Windows, "SysWOW64", @"WindowsPowerShell\v1.0\powershell.exe");
    private static readonly string Sysnative = Path.Combine(Windows, "Sysnative", @"WindowsPowerShell\v1.0\powershell.exe");
    private static readonly string Cmd = Path.Combine(Windows, "System32", "cmd.exe");
    private static readonly string CmdWow64 = Path.Combine(Windows, "SysWOW64", "cmd.exe");
    private static readonly Version WindowsVersion = new(10, 0, 26100, 9818);

    private const string Git = @"C:\LegacyApp\Git";
    private const string Git32 = @"C:\Program Files (x86)\Git";

    private static WindowsShellDetector.SystemInfo System(
        Architecture os = Architecture.X64, bool is64BitProcess = true, string? engine = "5.1.26100.9818",
        string? engine2 = null, WindowsShellDetector.GitInstallation[]? git = null, params string[] files) =>
        new(Windows, os, is64BitProcess, engine, engine2, WindowsVersion, git ?? [],
            path => files.Contains(path, StringComparer.OrdinalIgnoreCase));

    private static string[] GitFiles(string directory, string toolchain) =>
    [
        Path.Combine(directory, "bin", "bash.exe"),
        Path.Combine(directory, "git-bash.exe"),
        Path.Combine(directory, toolchain, "bin", "git.exe")
    ];

    [Fact]
    public void Detect_64BitWindows_FindsNativeAndX86()
    {
        var shells = WindowsShellDetector.Find(System(files: [Native, Wow64]));

        Assert.Equal(2, shells.Count);
        Assert.Equal(Native, shells[0].ExecutablePath);
        Assert.Equal(ShellArchitecture.X64, shells[0].Architecture);
        Assert.True(shells[0].IsNativeArchitecture);
        Assert.Equal(new Version(5, 1, 26100, 9818), shells[0].Version);
        Assert.Equal("Windows PowerShell", shells[0].Name);
        Assert.Equal("Windows PowerShell 5.1.26100", shells[0].Description);

        Assert.Equal(Wow64, shells[1].ExecutablePath);
        Assert.Equal("Windows PowerShell (x86)", shells[1].Name);
        Assert.NotEqual(shells[0].Id, shells[1].Id);
    }

    [Fact]
    public void Detect_32BitProcessOn64BitWindows_UsesSysnative()
    {
        // A 32-bit process would find the x86 powershell.exe under System32.
        var shells = WindowsShellDetector.Find(System(is64BitProcess: false, files: [Sysnative, Wow64]));

        Assert.Equal(Sysnative, shells[0].ExecutablePath);
        Assert.Equal(ShellArchitecture.X64, shells[0].Architecture);
    }

    [Fact]
    public void Detect_32BitWindows_HasNoX86Variant()
    {
        var shells = WindowsShellDetector.Find(System(os: Architecture.X86, is64BitProcess: false, files: [Native, Wow64]));

        var shell = Assert.Single(shells);
        Assert.Equal(ShellArchitecture.X86, shell.Architecture);
        Assert.Equal("Windows PowerShell", shell.Name);
    }

    [Fact]
    public void Detect_Arm64_NamesTheEmulatedVariant()
    {
        var shells = WindowsShellDetector.Find(System(os: Architecture.Arm64, files: [Native, Wow64]));

        Assert.Equal(ShellArchitecture.Arm64, shells[0].Architecture);
        Assert.Equal("Windows PowerShell (x86)", shells[1].Name);
    }

    [Fact]
    public void Detect_Engine2Enabled_AddsVersion2()
    {
        var shells = WindowsShellDetector.Find(System(engine2: "2.0", files: [Native]));

        Assert.Equal(2, shells.Count);
        Assert.Equal("Windows PowerShell 2.0", shells[1].Name);
        Assert.Equal("-Version 2", shells[1].Arguments);
        Assert.Equal(Native, shells[1].ExecutablePath);
        Assert.Equal("\"" + Native + "\" -Version 2", LocalShellService.CommandLine(shells[1]));
    }

    [Fact]
    public void Detect_NothingInstalled_FindsNothing()
    {
        Assert.Empty(WindowsShellDetector.Find(System(engine2: "2.0")));
    }

    [Fact]
    public void Detect_UnreadableVersion_StillOffersTheShell()
    {
        var shell = Assert.Single(WindowsShellDetector.Find(System(engine: "unknown", files: [Native])));

        Assert.Null(shell.Version);
        Assert.Equal("Windows PowerShell", shell.Description);
    }

    [Fact]
    public void Detect_CommandPrompt_FollowsPowerShellWithTheWindowsVersion()
    {
        var shells = WindowsShellDetector.Find(System(files: [Native, Wow64, Cmd, CmdWow64]));

        Assert.Equal(
            [
                (LocalShellKind.WindowsPowerShell, ShellArchitecture.X64),
                (LocalShellKind.WindowsPowerShell, ShellArchitecture.X86),
                (LocalShellKind.CommandPrompt, ShellArchitecture.X64),
                (LocalShellKind.CommandPrompt, ShellArchitecture.X86)
            ],
            shells.Select(s => (s.Kind, s.Architecture)));

        var cmd = shells[2];
        Assert.Equal(Cmd, cmd.ExecutablePath);
        Assert.Equal("Command Prompt", cmd.Name);
        Assert.Equal("Command Prompt 10.0.26100", cmd.Description);
        Assert.Equal("Command Prompt (x86)", shells[3].Name);
        Assert.Equal(CmdWow64, shells[3].ExecutablePath);
        Assert.Equal("\"" + Cmd + "\"", LocalShellService.CommandLine(cmd));
        Assert.Equal(4, shells.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void Detect_CommandPromptWithoutPowerShell_IsStillOffered()
    {
        var shell = Assert.Single(WindowsShellDetector.Find(System(engine: null, files: [Cmd])));

        Assert.Equal(LocalShellKind.CommandPrompt, shell.Kind);
        // Windows 10 is not "Command Prompt 10": only an old PowerShell engine is named by its version.
        Assert.Equal("Command Prompt", shell.Name);
    }

    [Fact]
    public void Detect_GitBash_FollowsTheCommandPrompt()
    {
        var shells = WindowsShellDetector.Find(System(git: [new(Git, "2.56.0.4")], files: [Cmd, .. GitFiles(Git, "ucrt64")]));

        Assert.Equal([LocalShellKind.CommandPrompt, LocalShellKind.GitBash], shells.Select(s => s.Kind));
        var bash = shells[1];
        Assert.Equal(Path.Combine(Git, "bin", "bash.exe"), bash.ExecutablePath);
        Assert.Equal("--login -i", bash.Arguments);
        // bin\bash.exe has no icon of its own.
        Assert.Equal(Path.Combine(Git, "git-bash.exe"), bash.IconPath);
        Assert.Equal(ShellArchitecture.X64, bash.Architecture);
        Assert.True(bash.IsNativeArchitecture);
        Assert.Equal("Git Bash", bash.Name);
        Assert.Equal("Git Bash 2.56.0", bash.Description);
        Assert.False(bash.CanRunAsAdministrator);
        Assert.True(shells[0].CanRunAsAdministrator);
        Assert.Equal($"\"{bash.ExecutablePath}\" --login -i", LocalShellService.CommandLine(bash));
    }

    [Fact]
    public void Detect_GitBash32Bit_IsTheX86VariantOfTheNativeOne()
    {
        // The 32-bit installation is listed first, as the registry may return it so.
        var shells = WindowsShellDetector.Find(System(git: [new(Git32, "2.47.1"), new(Git, null)],
            files: [.. GitFiles(Git32, "mingw32"), .. GitFiles(Git, "mingw64")]));

        Assert.Equal(2, shells.Count);
        Assert.True(shells[0].IsNativeArchitecture);
        Assert.Null(shells[0].Version);
        Assert.Equal("Git Bash", shells[0].Description);
        Assert.Equal(ShellArchitecture.X86, shells[1].Architecture);
        Assert.Equal("Git Bash (x86)", shells[1].Name);
        Assert.True(shells[1].IsVariantOf(shells[0]));
    }

    [Fact]
    public void Detect_GitBashOnArm64_KnowsTheArchitecture()
    {
        var shells = WindowsShellDetector.Find(System(os: Architecture.Arm64, git: [new(Git, "2.56.0")],
            files: GitFiles(Git, "clangarm64")));

        var bash = Assert.Single(shells);
        Assert.Equal(ShellArchitecture.Arm64, bash.Architecture);
        Assert.Equal("Git Bash", bash.Name);
    }

    [Fact]
    public void Detect_GitWithoutBash_IsNotOffered()
    {
        // A registered folder that was deleted, or a default folder without Git.
        var shells = WindowsShellDetector.Find(System(git: [new(Git, "2.56.0")],
            files: [Path.Combine(Git, "ucrt64", "bin", "git.exe")]));

        Assert.Empty(shells);
    }

    [Fact]
    public void IsVariantOf_OtherArchitectureOfTheSameShell()
    {
        var shells = WindowsShellDetector.Find(System(engine2: "2.0", files: [Native, Wow64, Cmd, CmdWow64]));
        var powerShell = shells.Single(s => s is { Kind: LocalShellKind.WindowsPowerShell, IsNativeArchitecture: true, Arguments: "" });
        var powerShellX86 = shells.Single(s => s is { Kind: LocalShellKind.WindowsPowerShell, IsNativeArchitecture: false });
        var powerShell2 = shells.Single(s => s.Arguments == "-Version 2");
        var cmd = shells.Single(s => s is { Kind: LocalShellKind.CommandPrompt, IsNativeArchitecture: true });
        var cmdX86 = shells.Single(s => s is { Kind: LocalShellKind.CommandPrompt, IsNativeArchitecture: false });

        Assert.True(powerShellX86.IsVariantOf(powerShell));
        Assert.True(cmdX86.IsVariantOf(cmd));
        Assert.Equal("x86", cmdX86.ArchitectureName);
        // Another shell, another engine or the native shell itself stay buttons of their own.
        Assert.False(cmdX86.IsVariantOf(powerShell));
        Assert.False(powerShell2.IsVariantOf(powerShell));
        Assert.False(powerShell.IsVariantOf(powerShell));
        Assert.False(powerShell.IsVariantOf(powerShellX86));
    }

    [Fact]
    public void CommandLine_QuotesThePath()
    {
        var profile = new LocalShellProfile(LocalShellKind.WindowsPowerShell, @"C:\Program Files\x\powershell.exe", "",
            null, ShellArchitecture.X64, true);

        Assert.Equal("\"C:\\Program Files\\x\\powershell.exe\"", LocalShellService.CommandLine(profile));
    }

    [Fact]
    public async Task DetectShells_ThisComputer_FindsPowerShellAndCommandPrompt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        var shells = await new LocalShellService().DetectShellsAsync();

        // Every supported Windows ships Windows PowerShell 5.1 and cmd.exe.
        Assert.Contains(shells, s => s.IsNativeArchitecture && s.Version is { Major: 5, Minor: 1 } && File.Exists(s.ExecutablePath));
        Assert.Contains(shells, s => s.Kind == LocalShellKind.CommandPrompt && s.IsNativeArchitecture
            && s.Version is { Major: >= 10 } && File.Exists(s.ExecutablePath));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task DetectShells_ThisComputer_FindsTheRegisteredGitBash()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GitForWindows");
        Assert.SkipWhen(key?.GetValue("InstallPath") is not string, "Git for Windows is not installed");
        var directory = (string)key!.GetValue("InstallPath")!;

        var shells = await new LocalShellService().DetectShellsAsync();

        var bash = Assert.Single(shells, s => s.Kind == LocalShellKind.GitBash
            && s.ExecutablePath.StartsWith(directory, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(bash.ExecutablePath));
        Assert.True(File.Exists(bash.IconPath));
        Assert.NotNull(bash.Version);
    }

    [Fact]
    public async Task GetIcon_ThisComputer_ReadsTheProgramIcons()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var service = new LocalShellService();

        foreach (var shell in await service.DetectShellsAsync())
        {
            var icon = await service.GetIconAsync(shell, 32);

            Assert.NotNull(icon);
            Assert.Equal((32, 32), (icon.Width, icon.Height));
            Assert.Equal(32 * 32 * 4, icon.Pixels.Length);
            // Some pixels are drawn and some are transparent: a real icon, not an empty or filled square.
            var alpha = icon.Pixels.Where((_, i) => i % 4 == 3).ToList();
            Assert.Contains(alpha, a => a == 255);
            Assert.Contains(alpha, a => a == 0);
        }
    }

    [Fact]
    public async Task GetIcon_MissingProgram_IsNull()
    {
        var profile = new LocalShellProfile(LocalShellKind.CommandPrompt, Path.Combine(Path.GetTempPath(), "no-such-shell.exe"), "",
            null, ShellArchitecture.X64, true);

        Assert.Null(await new LocalShellService().GetIconAsync(profile, 32));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Connection_ShowsOutputAndEndsWithTheProgram()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        var (output, ended) = await RunAsync("/c echo hello from conpty");

        Assert.Contains("hello from conpty", output);
        Assert.Equal((ConnectionStatus.Disconnected, (string?)null), ended);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Connection_ExitCodeIsReported()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        var (_, ended) = await RunAsync("/c exit 3");

        Assert.Equal(ConnectionStatus.Disconnected, ended.Status);
        Assert.Contains("exit code 3", ended.Error);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Connection_SendsInputAndDisconnectsWithoutError()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        var output = new StringBuilder();
        var echoed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<(ConnectionStatus, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connection = CreateCmd("/q /k");
        connection.ShellDataReceived += text =>
        {
            lock (output)
            {
                output.Append(text);
                if (output.ToString().Contains("typed-42")) echoed.TrySetResult();
            }
        };
        connection.StatusChanged += (status, error) =>
        {
            if (status == ConnectionStatus.Disconnected) ended.TrySetResult((status, error));
        };

        await connection.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.True(connection.IsConnected);

        connection.SendInput("echo typed-%NUMBER%\r");
        await echoed.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        connection.Disconnect();
        Assert.Equal((ConnectionStatus.Disconnected, (string?)null),
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        Assert.False(connection.IsConnected);
    }

    [SupportedOSPlatform("windows")]
    private static LocalShellConnection CreateCmd(string arguments)
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        // The variable proves the input reached cmd: only its expansion contains "typed-42".
        Environment.SetEnvironmentVariable("NUMBER", "42");
        return new LocalShellConnection("cmd", $"\"{cmd}\" {arguments}", Path.GetTempPath(), 80, 24);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<(string Output, (ConnectionStatus Status, string? Error) Ended)> RunAsync(string arguments)
    {
        var output = new StringBuilder();
        var ended = new TaskCompletionSource<(ConnectionStatus, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connection = CreateCmd(arguments);
        connection.ShellDataReceived += text => { lock (output) output.Append(text); };
        connection.StatusChanged += (status, error) =>
        {
            if (status == ConnectionStatus.Disconnected) ended.TrySetResult((status, error));
        };

        await connection.ConnectAsync(TestContext.Current.CancellationToken);
        var result = await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        lock (output) return (output.ToString(), result);
    }
}
