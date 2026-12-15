using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.Json;

internal static class PerformanceProbe
{
    private const string Draft = "ClipAI synthetic draft for startup measurement.";

    [STAThread]
    private static void Main(string[] args)
    {
        using var process = Process.GetCurrentProcess();
        var startUtc = process.StartTime.ToUniversalTime();
        if (args is ["seed", var fixture])
        {
            Seed(fixture);
            return;
        }

        if (args is not ["measure", var directory, var countText, var idleText])
            throw new ArgumentException("Expected seed <path> or measure <path> <image-count> <idle-seconds>.");
        var count = int.Parse(countText);
        var idle = TimeSpan.FromSeconds(int.Parse(idleText));

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var window = new PreviewForm(workspaceDirectory: directory);
        Exception? failure = null;
        window.Shown += (_, _) => window.BeginInvoke((Action)(async () =>
        {
            try
            {
                var tabs = Find<TabControl>(window).Single();
                if (tabs.TabCount != count + 1 || tabs.SelectedIndex != 0)
                    throw new InvalidOperationException("The isolated workspace did not restore its selected text tab.");
                var editor = Find<TextBox>(tabs.TabPages[0]).Single(box => box.Multiline && box.AcceptsTab && !box.ReadOnly);
                if (editor.Text != Draft || !editor.CanFocus)
                    throw new InvalidOperationException("The synthetic draft is not ready for editing.");
                window.Update();
                editor.Update();
                var readyMs = (DateTime.UtcNow - startUtc).TotalMilliseconds;
                process.Refresh();
                var cpuBefore = process.TotalProcessorTime;
                var idleClock = Stopwatch.StartNew();
                await Task.Delay(idle);
                idleClock.Stop();
                process.Refresh();
                var idleCpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
                var privateMiB = process.PrivateMemorySize64 / 1048576.0;
                var workingMiB = process.WorkingSet64 / 1048576.0;

                var imageCpu = process.TotalProcessorTime;
                double? imageMs = null;
                if (count > 0)
                {
                    var imageClock = Stopwatch.StartNew();
                    tabs.SelectedIndex = 1;
                    while (Find<PictureBox>(tabs.TabPages[1]).SingleOrDefault() is not { Image: not null })
                    {
                        if (imageClock.Elapsed > TimeSpan.FromSeconds(20))
                            throw new TimeoutException("First image tab did not render.");
                        await Task.Delay(10);
                    }
                    tabs.TabPages[1].Update();
                    Find<PictureBox>(tabs.TabPages[1]).Single().Update();
                    imageMs = imageClock.Elapsed.TotalMilliseconds;
                }

                process.Refresh();
                var imageCpuMs = (process.TotalProcessorTime - imageCpu).TotalMilliseconds;
                var imagePrivate = process.PrivateMemorySize64 / 1048576.0;
                tabs.SelectedIndex = 0;
                editor.Focus();
                // Exercise the same count indicator and visible editor on each revision.
                editor.Update();
                var initialLength = editor.TextLength;
                var editClock = Stopwatch.StartNew();
                var editCpu = process.TotalProcessorTime;
                for (var i = 0; i < 100; i++)
                {
                    editor.Select(editor.TextLength, 0);
                    editor.SelectedText = "あ";
                    Application.DoEvents();
                }
                process.Refresh();
                var editCpuMs = (process.TotalProcessorTime - editCpu).TotalMilliseconds;
                var editElapsed = editClock.Elapsed.TotalMilliseconds;
                var editPrivate = process.PrivateMemorySize64 / 1048576.0;
                var compare = Find<Button>(window).FirstOrDefault(b => b.AccessibleName == "差分を表示");
                var diffClock = Stopwatch.StartNew();
                var diffCpu = process.TotalProcessorTime;
                compare?.PerformClick();
                Application.DoEvents();
                window.Update();
                process.Refresh();
                bool shown = Find<RichTextBox>(window).Any(box => box.Visible);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    InsertedCharacters = editor.TextLength - initialLength,
                    EditElapsedMs = editElapsed,
                    DiffMs = shown ? diffClock.Elapsed.TotalMilliseconds : (double?)null,
                    DiffCpuMs = shown ? (process.TotalProcessorTime - diffCpu).TotalMilliseconds : (double?)null,
                    DiffPrivateMiB = shown ? process.PrivateMemorySize64 / 1048576.0 : (double?)null,
                    EditCpuMs = editCpuMs,
                    EditPrivateMiB = editPrivate,
                    ImageCpuMs = imageCpuMs,
                    ImagePrivateMiB = imagePrivate,
                    ReadyMs = readyMs,
                    IdleSeconds = idleClock.Elapsed.TotalSeconds,
                    IdleCpuMs = idleCpuMs,
                    PrivateMiB = privateMiB,
                    WorkingMiB = workingMiB,
                    ImageMs = imageMs
                }));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                window.Close();
            }
        }));
        Application.Run(window);
        if (failure is not null)
            throw new InvalidOperationException("Performance probe failed.", failure);
    }

    private static IEnumerable<T> Find<T>(Control parent) where T : Control
    {
        foreach (Control child in parent.Controls)
        {
            if (child is T match)
                yield return match;
            foreach (var descendant in Find<T>(child))
                yield return descendant;
        }
    }

    private static void Seed(string root)
    {
        using var textStore = new WorkspaceStore(Path.Combine(root, "text"));
        var text = new WorkspaceItem("Synthetic text", "Source", "", Draft, true, null);
        textStore.Save(new WorkspaceSnapshot(0, 2, [text]));

        using var images = new WorkspaceStore(Path.Combine(root, "images"));
        var items = new List<WorkspaceItem> { text };
        for (var index = 0; index < 8; index++)
        {
            var id = Guid.NewGuid();
            using var image = new Bitmap(3840, 2160);
            using (var graphics = Graphics.FromImage(image))
            {
                var bounds = new Rectangle(0, 0, image.Width, image.Height);
                using var brush = new LinearGradientBrush(bounds, Color.Navy,
                    Color.FromArgb(30 * index, 125, 215), 18f + index);
                graphics.FillRectangle(brush, bounds);
                for (var row = 1; row < 25; row++)
                    graphics.FillRectangle(Brushes.WhiteSmoke, 100 + index * 20, row * 80, 500 + row * 48, 18);
            }
            images.SaveImage(id, image);
            items.Add(new WorkspaceItem($"Synthetic image {index + 1}", null, "", "", false, id));
        }
        images.Save(new WorkspaceSnapshot(0, items.Count + 1, items));
    }
}
