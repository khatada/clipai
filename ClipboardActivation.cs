using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

internal static class ClipboardActivation
{
    public const string QuickArgument = "--quick";
    public const string ImportArgument = "--import-clipboard";
    public const string ShortcutKeys = "Ctrl+Alt+Shift+V";
    private const ushort ShellHotkey = (0x07 << 8) | 0x56; // Shift | Ctrl | Alt, V

    public static string InstanceName()
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"ClipAI.ClipboardImport.{user.User?.Value}.{process.SessionId}";
    }

    public static void ForwardImport(string pipeName, bool quick = false)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        pipe.Connect(3_000);
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcess))
            AllowSetForegroundWindow(serverProcess);
        pipe.WriteByte(quick ? (byte)2 : (byte)1);
    }

    public static async Task ListenAsync(string pipeName, Action<bool> import, CancellationToken stop)
    {
        var signal = new byte[1];
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
                read.CancelAfter(TimeSpan.FromSeconds(3));
                if (await pipe.ReadAsync(signal, read.Token).ConfigureAwait(false) == 1 && signal[0] is 1 or 2)
                    import(signal[0] == 2);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }

    public static string InstallShortcut(string programsDirectory, string executable, bool quick = false)
    {
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ClipAi.exeを直接起動してからショートカットを設定してください。");

        Directory.CreateDirectory(programsDirectory);
        var shortcutPath = Path.Combine(programsDirectory, quick ? "ClipAI - クイック操作.lnk" : "ClipAI - クリップボードを取り込む.lnk");
        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            shellLink.SetPath(executable);
            shellLink.SetArguments(quick ? QuickArgument : ImportArgument);
            shellLink.SetHotkey(quick ? (ushort)0x0751 : ShellHotkey);
            ((IPersistFile)shellLink).Save(shortcutPath, true);
            // Tell Explorer about the new or updated Start menu shortcut.
            SHChangeNotify(0x00002000, 0x0005, programsDirectory, IntPtr.Zero);
            return shortcutPath;
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellLink);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
        void GetIDList(out IntPtr itemIdList);
        void SetIDList(IntPtr itemIdList);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint eventId, uint flags, string item, IntPtr secondItem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
