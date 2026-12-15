using System.Diagnostics;
using System.Text.Json;

internal sealed class RequestUsage
{
    internal static readonly AsyncLocal<RequestUsage?> Current = new();
    private readonly Stopwatch clock = new();
    private string model = "";
    private int calls, patches, reported, priced;
    private long tokens;
    private decimal cost;
    internal static RequestUsage Start()
    {
        var usage = new RequestUsage();
        Current.Value = usage;
        usage.clock.Start();
        return usage;
    }
    internal void Stop() { clock.Stop(); Current.Value = null; }
    internal void Call(string name) { calls++; model = name; }
    internal void Applied() => patches++;
    internal void Observe(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return;
        if (u.TryGetProperty("total_tokens", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var n))
        { tokens += n; reported++; }
        if (u.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number &&
            c.TryGetDecimal(out var amount) && amount is >= 0 and < 1000000)
        { cost += amount; priced++; }
    }
    internal string Summary => calls == 0 ? "API呼び出しなし" :
        $"{model} · {clock.Elapsed.TotalSeconds:F1}秒 · API {calls}回 · パッチ {patches}件" +
        (reported == calls ? $" · {tokens} tokens" : "") + (priced == calls ? $" · cost {cost}" : "");
}

internal sealed partial class ImageItemView
{
    private RequestUsage usage = new();
}

internal sealed partial class PreviewForm
{
    internal void OpenRelated(TextItemView origin, string title, string body)
    {
        var page = tabs.TabPages.Cast<TabPage>().FirstOrDefault(p => View(p) == origin);
        var result = new TextItemView(body, editText);
        AttachItem(title, result, select: page == tabs.SelectedTab, temporary: origin.IsTemporary);
        if (page is not null)
        {
            var jump = new IconButton("\uE72B", "元タブへ");
            jump.Click += (_, _) => { if (!page.IsDisposed) tabs.SelectedTab = page; };
            result.ActionBar.Controls.Add(jump);
        }
        ScheduleWorkspaceSave();
    }

    internal void SaveDisplay(AppSettings settings)
    {
        if (!TrySaveAppearance(settings)) return;
        appearance = settings;
        foreach (TabPage page in tabs.TabPages)
            if (View(page) is TextItemView text) text.ApplyEditorOptions(settings, true);
    }
}

internal sealed partial class TextItemView
{
    private RequestUsage usage = new();
    private (string Body, int Start, int Length, string Prompt, bool Question, string Error)? failed;

    private void Repeat()
    {
        if (Host?.LastInstruction is { Length: > 0 } prompt) _ = RunEditAsync(prompt);
        else status.Text = "前回の指示がありません";
    }

    private void MoreCommands(List<(string, Action)> actions)
    {
        foreach (var name in Extras) actions.Add((name, () => Transform(name)));
        actions.Add(("置換  Ctrl+H", () => InlineSearch(true)));
        actions.Add(("前回の指示をAI送信  F4", Repeat));
        actions.Add(("AI使用量", () => status.Text = usage.Summary));
        if (Host is not { } owner) return;
        actions.Add(("質問をAI送信し回答を別タブへ", () => _ = RunEditAsync(instruction.Text, true)));
        if (failed is { } f)
        {
            actions.Add(("失敗した依頼を再送信", () =>
            {
                if (result.Text != f.Body || result.SelectionStart != f.Start || result.SelectionLength != f.Length)
                { status.Text = "対象が変わりました。範囲を確認してください"; return; }
                _ = RunEditAsync(f.Prompt, f.Question);
            }));
            actions.Add(("失敗した指示を修正", () => { instruction.Text = f.Prompt; FocusPrompt(); }));
            actions.Add(("エラー詳細をコピー", () =>
            {
                try { owner.WriteClipboard(() => Clipboard.SetText(f.Error), IsTemporary); }
                catch (System.Runtime.InteropServices.ExternalException) { status.Text = "コピーできません"; }
            }));
            actions.Add(("エラーから設定へ", owner.ShowSettings));
        }
        actions.Add(("本文フォントとサイズを設定", () =>
        {
            using var dialog = new FontDialog { Font = result.Font, MinSize = 7, MaxSize = 48, ShowEffects = false };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                owner.SaveDisplay(owner.Options with { BodyFont = dialog.Font.Name, Points = (int)Math.Round(dialog.Font.SizeInPoints) });
        }));
        actions.Add(("タブ幅を設定", () =>
        {
            if (int.TryParse(QuickDialog.Input(this, "タブ幅 1～16", tabColumns.ToString()), out var width) && width is >= 1 and <= 16)
                owner.SaveDisplay(owner.Options with { TabColumns = width });
        }));
        actions.Add(("現在の折り返し・行番号・文字サイズを既定にする", () =>
            owner.SaveDisplay(owner.Options with { Wrap = result.WordWrap, LineNumbers = numbers != null,
                BodyFont = result.Font.Name, Points = (int)Math.Round(result.Font.SizeInPoints) })));
        foreach (var v in (aiVersions ?? []).Reverse())
        {
            string label = $"版 {v.Number} {v.Name} {v.Created:MM/dd HH:mm}";
            actions.Add((label + " 別タブで開く", () => owner.OpenRelated(this, label, v.Text)));
            if (v.Instruction is { } prompt)
                actions.Add((label + " 指示を再利用", () => { instruction.Text = prompt; FocusPrompt(); }));
            actions.Add((label + " 名前を変更", () =>
            {
                if (QuickDialog.Input(this, "版の名前", v.Name ?? "") is not { Length: <= 80 } name || aiVersions is null) return;
                aiVersions = aiVersions.Select(x => x == v ? x with { Name = name } : x).ToArray();
                WorkspaceChanged?.Invoke();
            }));
        }
    }
}
