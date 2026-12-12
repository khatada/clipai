using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

internal static class ClipboardActivation
{
    public const string ImportArgument = "--import-clipboard";
    public const string ShortcutKeys = "Ctrl+Alt+Shift+V";
    private const string ShellHotkey = "CTRL+ALT+SHIFT+V";

    public static string InstanceName()
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"ClipAI.ClipboardImport.{user.User?.Value}.{process.SessionId}";
    }

    public static void ForwardImport(string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        pipe.Connect(3_000);
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcess))
            AllowSetForegroundWindow(serverProcess);
        pipe.WriteByte(1);
    }

    public static async Task ListenAsync(string pipeName, Action import, CancellationToken stop)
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
                if (await pipe.ReadAsync(signal, read.Token).ConfigureAwait(false) == 1 && signal[0] == 1)
                    import();
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }

    public static string InstallShortcut(string programsDirectory, string executable)
    {
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ClipAi.exeを直接起動してからショートカットを設定してください。");

        Directory.CreateDirectory(programsDirectory);
        var shortcutPath = Path.Combine(programsDirectory, "ClipAI - クリップボードを取り込む.lnk");
        var shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = executable;
            shortcut.Arguments = ImportArgument;
            shortcut.Hotkey = ShellHotkey;
            shortcut.Description = "コピー済みの内容をClipAIの新しいタブで開く";
            shortcut.Save();
            return shortcutPath;
        }
        finally
        {
            if (shortcut is not null)
                Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
