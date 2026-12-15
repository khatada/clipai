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

    private void MoreCommands(MenuEntries actions)
    {
        actions.Add("前回の指示をAI送信", Repeat, "F4");
        actions.Add("AI使用量", () => status.Text = usage.Summary);
        if (Host is not { } owner) return;
        actions.Add("質問をAI送信し回答を別タブへ", () => _ = RunEditAsync(instruction.Text, true));
        if (failed is { } f)
        {
            actions.Add("失敗した依頼を再送信", () =>
            {
                if (result.Text != f.Body || result.SelectionStart != f.Start || result.SelectionLength != f.Length)
                { status.Text = "対象が変わりました。範囲を確認してください"; return; }
                _ = RunEditAsync(f.Prompt, f.Question);
            });
            actions.Add("失敗した指示を修正", () => { instruction.Text = f.Prompt; FocusPrompt(); });
            actions.Add("エラー詳細をコピー", () =>
            {
                try { owner.WriteClipboard(() => Clipboard.SetText(f.Error), IsTemporary); }
                catch (System.Runtime.InteropServices.ExternalException) { status.Text = "コピーできません"; }
            });
            actions.Add("エラーから設定へ", owner.ShowSettings);
        }
    }

    internal void HistoryMenu(MenuEntries menu)
    {
        if (Processing) return;
        if (difference is not null)
        {
            menu.Add("この変更だけ戻す", RevertChange, "Ctrl+R");
            menu.Add("本文に戻る", () => ShowDiff(), "Esc");
            return;
        }
        menu.Add("原文と比較", () => ShowDiff(), "Ctrl+Shift+D", compare.Enabled);
        menu.Add("直前の版と比較", ComparePrevious, "Ctrl+Alt+D");
        menu.Add("バージョンを復元…", versions.PerformClick, enabled: versions.Enabled);
        menu.Add("次の変更", () => GoToChange(false), "F7", changes.Count > 0);
        menu.Add("前の変更", () => GoToChange(true), "Shift+F7", changes.Count > 0);
        foreach (var v in (aiVersions ?? []).Reverse())
        {
            string label = $"版 {v.Number} {v.Name} {v.Created:MM/dd HH:mm}";
            var actions = menu.Sub(label);
            actions.Add("この版と比較", () => ShowDiff(v.Text, label));
            actions.Add("別タブで開く", () => Host?.OpenRelated(this, label, v.Text));
            if (v.Instruction is { } prompt)
                actions.Add("指示を再利用", () => { instruction.Text = prompt; FocusPrompt(); });
            actions.Add("名前を変更", () =>
            {
                if (QuickDialog.Input(this, "版の名前", v.Name ?? "") is not { Length: <= 80 } name || aiVersions is null) return;
                aiVersions = aiVersions.Select(x => x == v ? x with { Name = name } : x).ToArray();
                WorkspaceChanged?.Invoke();
            });
        }
    }
}
