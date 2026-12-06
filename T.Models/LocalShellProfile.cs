namespace T.Models;

/// <summary>Kind of console program a local shell profile starts.</summary>
public enum LocalShellKind
{
    WindowsPowerShell,
    CommandPrompt,
    GitBash
}

/// <summary>Processor architecture of a local shell's executable.</summary>
public enum ShellArchitecture
{
    X64,
    X86,
    Arm64
}

/// <summary>A console program installed on this computer that can be opened in a terminal tab.</summary>
public sealed record LocalShellProfile(
    LocalShellKind Kind,
    string ExecutablePath,
    string Arguments,
    Version? Version,
    ShellArchitecture Architecture,
    bool IsNativeArchitecture)
{
    /// <summary>
    /// File with the program's icon when the executable has none of its own (Git Bash: git-bash.exe, as
    /// bin\bash.exe is a plain launcher); null to use <see cref="ExecutablePath"/>.
    /// </summary>
    public string? IconPath { get; init; }

    /// <summary>Stable key of this profile, for tab numbering ("Windows PowerShell (2)").</summary>
    public string Id => $"local:{Kind}:{Architecture}:{Version?.ToString(2)}";

    /// <summary>Short name for tabs: "Windows PowerShell", "Command Prompt (x86)", "Windows PowerShell 2.0".</summary>
    public string Name
    {
        get
        {
            var name = KindName;
            // 5.1 is the Windows PowerShell everybody means; only an older engine is named by its version.
            if (Kind == LocalShellKind.WindowsPowerShell && Version is { Major: < 5 }) name += " " + Version.ToString(2);
            return IsNativeArchitecture ? name : $"{name} ({ArchitectureName})";
        }
    }

    /// <summary>Name with the full version for tooltips: "Windows PowerShell 5.1.26100 (x86)", "Command Prompt 10.0.26100".</summary>
    public string Description
    {
        get
        {
            var name = KindName;
            if (Version is not null) name += " " + Version.ToString(Version.Build >= 0 ? 3 : 2);
            return IsNativeArchitecture ? name : $"{name} ({ArchitectureName})";
        }
    }

    /// <summary>
    /// The same shell for another processor architecture ("Windows PowerShell (x86)" for the native
    /// "Windows PowerShell"): offered in the menu of <paramref name="main"/> instead of as a shell of its own.
    /// </summary>
    public bool IsVariantOf(LocalShellProfile main) =>
        !IsNativeArchitecture && main.IsNativeArchitecture && Kind == main.Kind && Arguments == main.Arguments;

    /// <summary>
    /// Worth offering "Run as administrator": Windows PowerShell and the Command Prompt administer the
    /// computer, Git Bash is for repositories and needs no administrator rights.
    /// </summary>
    public bool CanRunAsAdministrator => Kind != LocalShellKind.GitBash;

    /// <summary>"x64", "x86" or "ARM64".</summary>
    public string ArchitectureName => Architecture switch
    {
        ShellArchitecture.X86 => "x86",
        ShellArchitecture.Arm64 => "ARM64",
        _ => "x64"
    };

    private string KindName => Kind switch
    {
        LocalShellKind.WindowsPowerShell => "Windows PowerShell",
        LocalShellKind.CommandPrompt => "Command Prompt",
        LocalShellKind.GitBash => "Git Bash",
        _ => Kind.ToString()
    };
}
