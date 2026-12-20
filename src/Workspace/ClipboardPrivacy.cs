using System.Runtime.InteropServices;

internal static class ClipboardPrivacy
{
    internal const string ExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    internal const string IncludeInHistory = "CanIncludeInClipboardHistory";
    internal const string UploadToCloud = "CanUploadToCloudClipboard";

    private const uint GmemMoveableZeroInit = 0x0042;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    internal static bool ProtectCurrentItem()
    {
        var formats = new[]
        {
            RegisterClipboardFormat(ExcludeFromMonitor),
            RegisterClipboardFormat(IncludeInHistory),
            RegisterClipboardFormat(UploadToCloud)
        };
        if (formats.Any(format => format == 0) || !OpenClipboard(IntPtr.Zero)) return false;
        try
        {
            foreach (var format in formats)
                if (!SetDword(format, 0)) return false;
            return true;
        }
        finally { CloseClipboard(); }
    }

    internal static bool IsProtected()
    {
        return Clipboard.ContainsData(ExcludeFromMonitor) &&
            Clipboard.ContainsData(IncludeInHistory) &&
            Clipboard.ContainsData(UploadToCloud);
    }

    private static bool SetDword(uint format, int value)
    {
        var memory = GlobalAlloc(GmemMoveableZeroInit, (UIntPtr)sizeof(int));
        if (memory == IntPtr.Zero) return false;
        var address = GlobalLock(memory);
        if (address == IntPtr.Zero) { GlobalFree(memory); return false; }
        Marshal.WriteInt32(address, value);
        GlobalUnlock(memory);
        if (SetClipboardData(format, memory) != IntPtr.Zero) return true;
        GlobalFree(memory);
        return false;
    }
}
