using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace T.Services;

/// <summary>
/// A console program attached to a Windows pseudo console (ConPTY): the console speaks VT sequences
/// over <see cref="Input"/> and <see cref="Output"/> (UTF-8), like a PTY on Linux.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class PseudoConsole : IDisposable
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const int StartfUseStdHandles = 0x00000100;
    private static readonly IntPtr ProcThreadAttributePseudoConsole = 0x00020016;

    private readonly Lock _gate = new();
    private IntPtr _handle;
    private readonly ProcessWaitHandle _process;
    private bool _disposed;

    /// <summary>Keyboard input for the program (VT sequences, UTF-8).</summary>
    public FileStream Input { get; }

    /// <summary>Screen output of the program (VT sequences, UTF-8). Ends when the console is closed.</summary>
    public FileStream Output { get; }

    /// <summary>Signaled when the program has exited.</summary>
    public WaitHandle Exited => _process;

    private PseudoConsole(IntPtr handle, ProcessWaitHandle process, FileStream input, FileStream output)
    {
        _handle = handle;
        _process = process;
        Input = input;
        Output = output;
    }

    /// <summary>Starts <paramref name="commandLine"/> in a new pseudo console of the given size.</summary>
    public static PseudoConsole Start(string commandLine, string? workingDirectory, short columns, short rows)
    {
        if (!CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!CreatePipe(out var outputRead, out var outputWrite, IntPtr.Zero, 0))
        {
            inputRead.Dispose();
            inputWrite.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        IntPtr console = IntPtr.Zero;
        IntPtr attributes = IntPtr.Zero;
        IntPtr commandLineBuffer = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(new Coord(columns, rows), inputRead, outputWrite, 0, out console));

            // The console holds its own duplicates of its pipe ends; ours would keep the output open after it closes.
            inputRead.Dispose();
            outputWrite.Dispose();

            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributePseudoConsole, console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var startupInfo = new StartupInfoEx
            {
                StartupInfo = new StartupInfo
                {
                    cb = Marshal.SizeOf<StartupInfoEx>(),
                    // Empty standard handles: otherwise the program inherits ours (redirected when T runs
                    // from a debugger or a script) and writes past the pseudo console.
                    dwFlags = StartfUseStdHandles
                },
                lpAttributeList = attributes
            };

            // CreateProcessW may write into the command line, so it gets a buffer of its own.
            commandLineBuffer = Marshal.StringToHGlobalUni(commandLine);
            if (!CreateProcess(null, commandLineBuffer, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent,
                    IntPtr.Zero, workingDirectory, ref startupInfo, out var processInfo))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            CloseHandle(processInfo.hThread);
            var result = new PseudoConsole(console, new ProcessWaitHandle(processInfo.hProcess),
                new FileStream(inputWrite, FileAccess.Write, 1), new FileStream(outputRead, FileAccess.Read, 1));
            console = IntPtr.Zero;
            return result;
        }
        catch
        {
            if (console != IntPtr.Zero) ClosePseudoConsole(console);
            inputRead.Dispose();
            inputWrite.Dispose();
            outputRead.Dispose();
            outputWrite.Dispose();
            throw;
        }
        finally
        {
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
            if (commandLineBuffer != IntPtr.Zero) Marshal.FreeHGlobal(commandLineBuffer);
        }
    }

    public void Resize(short columns, short rows)
    {
        lock (_gate)
        {
            if (_handle != IntPtr.Zero)
                _ = ResizePseudoConsole(_handle, new Coord(columns, rows));
        }
    }

    /// <summary>The exit code once the program has exited.</summary>
    public bool TryGetExitCode(out int exitCode)
    {
        exitCode = 0;
        lock (_gate)
        {
            if (_disposed || !GetExitCodeProcess(_process.SafeWaitHandle, out var code) || code == StillActive)
                return false;
            exitCode = (int)code;
            return true;
        }
    }

    /// <summary>
    /// Closes the console: programs still attached to it end, and <see cref="Output"/> reaches its end
    /// once the remaining output is read. May block until that output is read.
    /// </summary>
    public void Close()
    {
        IntPtr handle;
        lock (_gate)
        {
            handle = _handle;
            _handle = IntPtr.Zero;
        }
        if (handle != IntPtr.Zero) ClosePseudoConsole(handle);
    }

    public void Dispose()
    {
        Close();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Input.Dispose();
        Output.Dispose();
        _process.Dispose();
    }

    private const uint StillActive = 259;

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(IntPtr process) => SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Coord(short x, short y)
    {
        public readonly short X = x;
        public readonly short Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [LibraryImport("kernel32.dll")]
    private static partial int CreatePseudoConsole(Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [LibraryImport("kernel32.dll")]
    private static partial int ResizePseudoConsole(IntPtr hPC, Coord size);

    [LibraryImport("kernel32.dll")]
    private static partial void ClosePseudoConsole(IntPtr hPC);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string? lpApplicationName, IntPtr lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags,
        IntPtr lpEnvironment, string? lpCurrentDirectory, ref StartupInfoEx lpStartupInfo, out ProcessInformation lpProcessInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeWaitHandle hProcess, out uint lpExitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
