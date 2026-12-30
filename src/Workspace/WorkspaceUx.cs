using System.Text;

internal sealed partial class PreviewForm
{
    private Rectangle normalBounds;
    private bool wasMaximized;
    private bool quickWasTopMost;
    private readonly Dictionary<TabPage, TabPage> sources = [];
    private ToolStripDropDown? thumbnail;
    private TabPage? hovered;
    internal AppSettings Options => appearance;

    private void SetupWorkspace()
    {
        var blank = new IconButton("\uE710", "空のタブ (Ctrl+N)");
        blank.Click += (_, _) => NewDraft();
        var pin = new IconButton("\uE718", "最前面を切り替え");
        pin.Click += (_, _) =>
        {
            TopMost = !TopMost;
            pin.Text = TopMost ? "\uE77A" : "\uE718";
            pin.SetDescription(TopMost ? "最前面を解除" : "最前面に固定");
        };
        tools.Controls.AddRange([blank, pin]);
        tools.Controls.SetChildIndex(blank, 1);
        tools.Controls.SetChildIndex(pin, 3);
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                foreach (var path in paths)
                {
                    if (IsDisposed) break;
                    await ImportFileAsync(path);
                }
        };
        tabs.ShowToolTips = false;
        tabs.MouseMove += (_, e) =>
        {
            if (hovered is not null && (!tabs.TabPages.Contains(hovered) ||
                !tabs.GetTabRect(tabs.TabPages.IndexOf(hovered)).Contains(e.Location)))
                HideThumbnail();
        };
        tabs.MouseHover += (_, _) =>
        {
            var point = tabs.PointToClient(Cursor.Position);
            for (int i = 0; i < tabs.TabCount; i++)
                if (tabs.GetTabRect(i).Contains(point))
                {
                    ShowThumbnail(tabs.TabPages[i], tabs.GetTabRect(i));
                    break;
                }
        };
        tabs.MouseDown += (_, _) => HideThumbnail();
        tabs.MouseLeave += (_, _) => HideThumbnail();
        Deactivate += (_, _) => HideThumbnail();
        Disposed += (_, _) => HideThumbnail();
        FormClosed += (_, _) => SavePosition();
    }

    private void HideThumbnail()
    {
        var old = thumbnail;
        hovered = null;
        thumbnail = null;
        old?.Dispose();
    }

    private async void ShowThumbnail(TabPage page, Rectangle tab)
    {
        if (MouseButtons != MouseButtons.None || !ContainsFocus || hovered == page)
            return;
        HideThumbnail();
        hovered = page;
        Control content;
        if (page.Controls.OfType<ImageItemView>().FirstOrDefault() is { } image)
        {
            var preview = new PictureBox { Size = new Size(235, 135), SizeMode = PictureBoxSizeMode.Zoom, Image = image.Image };
            content = preview;
        }
        else if (page.Tag is WorkspaceItem { ImageId: { } id } && workspace is { } store)
        {
            try
            {
                var small = await Task.Run(() => store.LoadThumbnail(id));
                if (hovered != page || page.IsDisposed || IsDisposed)
                {
                    small.Dispose();
                    return;
                }
                content = new PictureBox { Size = new Size(235, 135), SizeMode = PictureBoxSizeMode.CenterImage, Image = small };
                content.Disposed += (_, _) => small.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or
                OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                return;
            }
        }
        else
        {
            var text = page.Controls.OfType<TextItemView>().FirstOrDefault()?.Snippet()
                ?? (page.Tag is WorkspaceItem item && item.ImageId is null ? (item.HasResult ? item.Result : item.Source!) : page.Text);
            content = new Label { Size = new Size(260, 100), UseMnemonic = false, Padding = new Padding(6),
                Text = text[..Math.Min(text.Length, 300)], AutoEllipsis = true };
        }
        WindowAppearance.ApplyPalette(content, DarkMode);
        thumbnail = new ToolStripDropDown { AutoClose = false };
        thumbnail.Items.Add(new ToolStripControlHost(content));
        thumbnail.Show(tabs, new Point(tab.Left, tab.Bottom + 3));
    }

    private void NewDraft()
    {
        var view = new TextItemView("", editText);
        AddItem("無題", view, dirty: false);
        view.FocusBody();
    }

    internal void DuplicateTab()
    {
        if (tabs.SelectedTab is not { } page || page.Controls.Count == 0)
            return;
        if (page.Controls[0] is TextItemView text)
        {
            var data = text.CaptureWorkspaceItem(page.Text);
            AttachItem(page.Text + " (コピー)", new TextItemView(data.Source!, editText, data), temporary: Temporary(page));
        }
        else if (page.Controls[0] is ImageItemView image)
            AttachItem(page.Text + " (コピー)", CreateImageView((Image)image.Image.Clone()), temporary: Temporary(page));
        else if (page.Controls[0] is MixedNote note)
            AttachItem(page.Text + " (コピー)", new MixedNote(note.DocumentRtf), temporary: Temporary(page));
        ScheduleWorkspaceSave();
    }

    internal async Task ImportFileAsync(string path, bool associate = false)
    {
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            var image = extension is ".png" or ".jpg" or ".jpeg";
            if (!image && extension is not (".txt" or ".log" or ".md" or ".markdown" or ".json" or ".csv"))
            {
                status.Text = "未対応のファイル形式です";
                return;
            }
            if (associate && SelectAssociatedFile(path))
                return;

            var info = new FileInfo(path);
            if (info.Length > (image ? MaxImageFileBytes : MaxTextFileBytes))
                throw new InvalidDataException(image ? "画像は32 MiBまで開けます" : "テキストは4 MiBまで開けます");
            var title = Path.GetFileName(path);
            if (image)
            {
                var bitmap = await Task.Run(() =>
                {
                    using var source = Image.FromFile(path);
                    if ((long)source.Width * source.Height > 32_000_000)
                        throw new InvalidDataException("画像は3,200万画素まで開けます");
                    return new Bitmap(source);
                });
                var adopted = false;
                try
                {
                    if (!IsDisposed)
                        await InvokeAsync(() =>
                        {
                            var view = CreateImageView(bitmap);
                            AttachItem(title, view, dirty: !associate);
                            if (associate && tabs.SelectedTab is { } page)
                            {
                                BindFile(page, path, "image", "", false);
                                AddRecent(path);
                            }
                            adopted = true;
                            ScheduleWorkspaceSave();
                        });
                }
                finally { if (!adopted) bitmap.Dispose(); }
            }
            else
            {
                var data = await ReadTextFileAsync(path);
                if (IsDisposed) return;
                await InvokeAsync(() =>
                {
                    AttachItem(title, new TextItemView(data.Text, editText), dirty: !associate);
                    if (associate && tabs.SelectedTab is { } page)
                    {
                        BindFile(page, path, data.EncodingName, data.NewLine, false);
                        AddRecent(path);
                    }
                    ScheduleWorkspaceSave();
                });
            }
        }
        catch (InvalidOperationException) when (IsDisposed || Disposing) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            if (!IsDisposed) await InvokeAsync(() =>
            {
                status.Text = ex is InvalidDataException && !string.IsNullOrWhiteSpace(ex.Message)
                    ? ex.Message : $"ファイルを開けません（{ex.GetType().Name}）。サイズ・文字コード・形式を確認してください";
            });
        }
    }

    private void ToggleQuick() => ToggleQuick(false);

    private void ToggleQuick(bool force)
    {
        if (!normalBounds.IsEmpty && !force)
        {
            Bounds = normalBounds;
            normalBounds = Rectangle.Empty;
            if (wasMaximized) WindowState = FormWindowState.Maximized;
            TopMost = quickWasTopMost;
            Text = "ClipAI";
            return;
        }
        if (normalBounds.IsEmpty)
        {
            wasMaximized = WindowState == FormWindowState.Maximized;
            quickWasTopMost = TopMost;
            if (wasMaximized) WindowState = FormWindowState.Normal;
            normalBounds = Bounds;
            var size = new Size(650, 380);
            var pointer = Cursor.Position;
            Bounds = FitWindow(new Rectangle(pointer.X - size.Width / 2, pointer.Y + 16, size.Width, size.Height));
            TopMost = true;
            Text = "ClipAI  ·  変換レンズ  Ctrl+Shift+Q で通常画面";
            BringToFront();
        }
        int count = tabs.TabCount;
        AddClipboardItem();
        if (tabs.TabCount > count && tabs.SelectedTab?.Controls.OfType<TextItemView>().FirstOrDefault() is { } view)
            view.QuickActions();
    }

    private Rectangle FitWindow(Rectangle desired)
    {
        var screen = Screen.FromRectangle(desired).WorkingArea;
        int w = Math.Min(screen.Width, Math.Max(MinimumSize.Width, desired.Width));
        int h = Math.Min(screen.Height, Math.Max(MinimumSize.Height, desired.Height));
        return new Rectangle(Math.Clamp(desired.X, screen.Left, screen.Right - w),
            Math.Clamp(desired.Y, screen.Top, screen.Bottom - h), w, h);
    }

    private void RestorePosition()
    {
        var parts = appearance.Position.Split(',');
        if (parts.Length != 5 || !parts.All(p => int.TryParse(p, out var n) && n is >= -100000 and <= 100000))
            return;
        var a = Array.ConvertAll(parts, part => int.Parse(part));
        Bounds = FitWindow(new Rectangle(a[0], a[1], a[2], a[3]));
        if (a[4] == 1) WindowState = FormWindowState.Maximized;
    }

    private void SavePosition()
    {
        if (settingsPath is null || !workspaceReady || !settingsLoaded) return;
        var rect = !normalBounds.IsEmpty ? normalBounds : WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        bool max = normalBounds.IsEmpty ? WindowState == FormWindowState.Maximized : wasMaximized;
        var position = $"{rect.X},{rect.Y},{rect.Width},{rect.Height},{(max ? 1 : 0)}";
        if (position != appearance.Position)
            TrySaveAppearance(appearance with { Position = position });
    }
    private bool settingsLoaded;

    private void ConnectOcr(ImageItemView origin, TextItemView output)
    {
        var image = tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => View(page) == origin);
        if (image is null || output.Parent is not TabPage text) return;
        sources[text] = image;
        output.ConnectSource(image, origin);
        if (origins.TryGetValue(image, out var target)) origins[text] = target;
        if (origin.ActionBar.Controls.OfType<Button>().Any(b => b.AccessibleName == "抽出結果へ")) return;
        var jump = new IconButton("\uE8A5", "抽出結果へ");
        jump.Click += (_, _) =>
        {
            var results = sources.Where(x => x.Value == image).Select(x => x.Key).ToArray();
            if (results.Length == 1) tabs.SelectedTab = results[0];
            else if (results.Length > 1)
                QuickDialog.Choose(this, "抽出結果", results.Select(p => (p.Text, (Action)(() =>
                { if (!p.IsDisposed) tabs.SelectedTab = p; }))).ToList());
        };
        origin.ActionBar.Controls.Add(jump);
    }

    private void ForgetLinks(TabPage page)
    {
        sources.Remove(page);
        foreach (var tab in sources.Where(x => x.Value == page).Select(x => x.Key).ToArray())
        {
            (View(tab) as TextItemView)?.DisconnectSource();
            sources.Remove(tab);
        }
    }
}
