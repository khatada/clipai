using System.Runtime.InteropServices;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new PreviewForm());
    }
}

internal sealed class PreviewForm : Form
{
    private readonly TextBox source = new() { Multiline = true, ReadOnly = true };
    private readonly TextBox result = new() { Multiline = true, AcceptsReturn = true, AcceptsTab = true };
    private readonly TextBox instruction = new() { PlaceholderText = "例：誤字脱字を直す" };
    private readonly Button edit = new() { Text = "AI編集", AutoSize = true };
    private readonly Button copy = new() { Text = "結果をコピー", AutoSize = true, Enabled = false };
    private readonly Label status = new() { AutoSize = true };
    private readonly CancellationTokenSource lifetime = new();

    public PreviewForm()
    {
        Text = "ClipAI";
        Width = 960;
        Height = 600;
        MinimumSize = new Size(570, 320);
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        instruction.Dock = DockStyle.Fill;
        layout.Controls.Add(instruction, 0, 0);
        layout.SetColumnSpan(instruction, 2);
        layout.Controls.Add(new Label { Text = "原文", AutoSize = true }, 0, 1);
        layout.Controls.Add(new Label { Text = "編集後（編集可）", AutoSize = true }, 1, 1);

        foreach (var box in new[] { source, result })
        {
            box.Dock = DockStyle.Fill;
            box.ScrollBars = ScrollBars.Both;
            box.WordWrap = false;
        }
        layout.Controls.Add(source, 0, 2);
        layout.Controls.Add(result, 1, 2);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([edit, copy, status]);
        layout.Controls.Add(actions, 0, 3);
        layout.SetColumnSpan(actions, 2);
        Controls.Add(layout);

        Shown += (_, _) => ReadClipboard();
        FormClosed += (_, _) => lifetime.Cancel();
        edit.Click += async (_, _) => await RunEditAsync();
        copy.Click += (_, _) => CopyResult();
    }

    private void ReadClipboard()
    {
        try
        {
            source.Text = Clipboard.GetText(TextDataFormat.UnicodeText);
            edit.Enabled = source.Text.Length != 0;
            status.Text = edit.Enabled ? "クリップボードから読み込みました" : "テキストをコピーしてから起動してください";
        }
        catch (ExternalException)
        {
            edit.Enabled = false;
            status.Text = "クリップボードを読み込めませんでした";
        }
    }

    private async Task RunEditAsync()
    {
        if (string.IsNullOrWhiteSpace(instruction.Text))
        {
            status.Text = "編集指示を入力してください";
            return;
        }

        edit.Enabled = copy.Enabled = result.Enabled = false;
        result.Clear();
        status.Text = "編集中…";
        try
        {
            var edited = await PatchAgent.EditAsync(source.Text, instruction.Text, lifetime.Token);
            if (IsDisposed || lifetime.IsCancellationRequested)
                return;
            result.Text = edited;
            copy.Enabled = true;
            status.Text = edited == source.Text ? "変更なし" : "編集結果を確認してください";
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        {
            status.Text = "編集に失敗しました";
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            if (!IsDisposed && !lifetime.IsCancellationRequested)
                edit.Enabled = result.Enabled = true;
        }
    }

    private void CopyResult()
    {
        try
        {
            if (result.Text.Length == 0)
                Clipboard.Clear();
            else
                Clipboard.SetText(result.Text, TextDataFormat.UnicodeText);
            status.Text = "結果をコピーしました";
        }
        catch (ExternalException)
        {
            status.Text = "クリップボードにコピーできませんでした";
        }
    }
}
