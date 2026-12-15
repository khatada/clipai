internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var workspaceDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipAI", "Workspace");
        Run(args, ClipboardActivation.InstanceName(), workspaceDirectory);
    }

    internal static void Run(string[] args, string instance, string workspaceDirectory)
    {
        var quick = args.Contains(ClipboardActivation.QuickArgument, StringComparer.Ordinal);
        using var mutex = new Mutex(false, @"Local\" + instance);
        if (!TryAcquire(mutex))
        {
            try
            {
                ClipboardActivation.ForwardImport(instance, quick);
                return;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // The first window may have closed while this launch was connecting.
                if (!TryAcquire(mutex))
                {
                    MessageBox.Show("起動済みのClipAIへ取り込みを送信できませんでした。", "ClipAI",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
        }

        try
        {
            using var window = new PreviewForm(workspaceDirectory: workspaceDirectory,
                quickOnStartup: quick, importOnStartup: args.Contains(ClipboardActivation.ImportArgument, StringComparer.Ordinal));
            using var stop = new CancellationTokenSource();
            var listener = Task.CompletedTask;
            window.Shown += (_, _) => listener = ClipboardActivation.ListenAsync(instance, compact =>
            {
                try
                {
                    if (window.IsHandleCreated && !window.IsDisposed)
                        window.BeginInvoke((Action)(() => window.ActivateAndImport(compact)));
                }
                catch (InvalidOperationException) when (window.Disposing || window.IsDisposed || !window.IsHandleCreated) { }
            }, stop.Token);

            try { Application.Run(window); }
            finally
            {
                stop.Cancel();
                listener.GetAwaiter().GetResult();
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }
}
