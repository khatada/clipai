namespace ClipAi.GuiChecks;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Clipboard.SetText("元の文章");
        var requests = 0;
        using var window = new PreviewForm((text, _, _) =>
        {
            Equal("元の文章", text, "AI input");
            requests++;
            return Task.FromResult("AIで編集した文章");
        });
        window.Show();
        Application.DoEvents();

        var tabs = Find<TabControl>(window);
        Equal(1, tabs.TabCount, "Initial text tab");
        var firstTextTab = tabs.SelectedTab!;
        CheckImageRoundTrip(window, tabs);
        Console.WriteLine("PASS: image import, preview and clipboard round trip");

        tabs.SelectedTab = firstTextTab;
        var result = Find<TextBox>(firstTextTab, box => box.Multiline && !box.ReadOnly);
        PasteResult(result, "手入力1");
        Equal(true, Find<Button>(firstTextTab, button => button.Text == "元に戻す").Enabled, "First manual edit entered history");
        PasteResult(result, "手入力2");
        CheckDiff(window, firstTextTab);
        Console.WriteLine("PASS: diff dialog shows removed and added text");

        Click(firstTextTab, "元に戻す");
        Equal("手入力1", result.Text, "Undo manual input");
        Click(firstTextTab, "やり直す");
        Equal("手入力2", result.Text, "Redo manual input");
        Click(firstTextTab, "誤字・脱字を修正");
        Equal(1, requests, "One AI request");
        Equal("AIで編集した文章", result.Text, "AI result");
        Click(firstTextTab, "元に戻す");
        Equal("手入力2", result.Text, "One undo for an AI response");
        Click(firstTextTab, "やり直す");
        Equal("AIで編集した文章", result.Text, "Redo AI response");

        Clipboard.SetText("別のテキスト");
        Click(window, "クリップボードから追加");
        var secondTextTab = tabs.SelectedTab!;
        Equal(false, Find<Button>(secondTextTab, button => button.Text == "元に戻す").Enabled, "Independent tab history");
        tabs.SelectedTab = firstTextTab;
        Click(firstTextTab, "元に戻す");
        Equal("手入力2", result.Text, "Original tab retains its history");
        Console.WriteLine("PASS: manual and AI undo/redo; independent tab histories");
        window.Close();
    }

    private static void CheckImageRoundTrip(PreviewForm window, TabControl tabs)
    {
        using var screenshot = new Bitmap(13, 9);
        screenshot.SetPixel(4, 3, Color.CornflowerBlue);
        Clipboard.SetImage(screenshot);
        Click(window, "クリップボードから追加");

        Equal(2, tabs.TabCount, "Image imported into its own tab");
        var imageTab = tabs.SelectedTab!;
        var preview = Find<PictureBox>(imageTab);
        Equal(PictureBoxSizeMode.Zoom, preview.SizeMode, "Image zoom mode");
        Equal(screenshot.Size, preview.Image?.Size ?? Size.Empty, "Preview image size");

        Clipboard.SetText("clipboard replaced after image import");
        Click(imageTab, "画像をコピー");
        using var copied = Clipboard.GetImage() ?? throw new InvalidOperationException("The clipboard contains no copied image.");
        Equal(screenshot.Size, copied.Size, "Copied image size");
        using var copiedBitmap = new Bitmap(copied);
        Equal(screenshot.GetPixel(4, 3).ToArgb(), copiedBitmap.GetPixel(4, 3).ToArgb(), "Copied image pixel");
    }

    private static void CheckDiff(PreviewForm window, TabPage tab)
    {
        bool verified = false;
        Exception? failure = null;
        window.BeginInvoke((Action)(() =>
        {
            var dialog = Application.OpenForms.Cast<Form>().SingleOrDefault(form => form.Text == "原文と編集結果の差分");
            try
            {
                if (dialog is null)
                    throw new InvalidOperationException("The diff window did not open.");

                var diff = Find<RichTextBox>(dialog);
                var removed = diff.Text.IndexOf("- 元の文章", StringComparison.Ordinal);
                var added = diff.Text.IndexOf("+ 手入力2", StringComparison.Ordinal);
                Equal(true, removed >= 0 && added >= 0, "Diff includes removed and added lines");
                diff.Select(removed, 1);
                Equal(Color.MistyRose.ToArgb(), diff.SelectionBackColor.ToArgb(), "Removed line color");
                diff.Select(added, 1);
                Equal(Color.Honeydew.ToArgb(), diff.SelectionBackColor.ToArgb(), "Added line color");
                verified = true;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                dialog?.Close();
            }
        }));

        Click(tab, "差分を表示");
        if (failure is not null)
            throw new InvalidOperationException("Diff window check failed.", failure);
        Equal(true, verified, "Diff dialog was inspected");
    }

    private static void PasteResult(TextBox editor, string value)
    {
        editor.Focus();
        editor.SelectAll();
        Clipboard.SetText(value);
        editor.Paste();
        Application.DoEvents();
        Equal(value, editor.Text, "Pasted result text");
    }

    private static void Click(Control root, string caption)
    {
        var button = Find<Button>(root, item => item.Text == caption);
        Equal(true, button.Enabled && button.Visible, $"Button can be clicked: {caption}");
        button.PerformClick();
        Application.DoEvents();
    }

    private static T Find<T>(Control root, Func<T, bool>? predicate = null) where T : Control
        => Descendants(root).OfType<T>().Single(control => predicate is null || predicate(control));

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{description}: expected [{expected}], got [{actual}].");
    }
}
