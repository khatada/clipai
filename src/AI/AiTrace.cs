using System.Text.Json;

internal static class AiTrace
{
    private static readonly object Gate = new();
    private static readonly Queue<string> Entries = new();
    private static string error = "";
    private static volatile bool enabled;
    private static int generation;
    // Set only inside an async operation. Its ExecutionContext follows retries and
    // worker tasks, while the caller's context is restored when control returns.
    private static readonly AsyncLocal<bool> Excluded = new();
    internal static void ExcludeCurrentOperation() => Excluded.Value = true;
    internal static int Ticket => enabled && !Excluded.Value ? Volatile.Read(ref generation) : -1;
    internal static string Snapshot { get { lock (Gate) return string.Join("\r\n\r\n", Entries); } }
    internal static void Reset(bool start = false)
    {
        lock (Gate)
        {
            enabled = false;
            generation++;
            Entries.Clear();
            if (!start) error = "";
            enabled = start;
        }
    }

    internal static void Record(int ticket, string label, string body, string key = "")
    {
        if (ticket < 0 || Excluded.Value) return;
        lock (Gate)
        {
            if (!enabled || ticket != generation) return;
            if (key.Length != 0) body = body.Replace(key, "[非表示]", StringComparison.Ordinal);
            if (body.Length > 16384) body = body[..16384] + "…（省略）";
            if (Entries.Count >= 24) Entries.Dequeue();
            Entries.Enqueue($"{DateTime.Now:HH:mm:ss.fff}  {label}\r\n{body}");
        }
    }

    internal static string Failure(string operation, Exception ex)
    {
        var reason = ex switch
        {
            OperationCanceledException => "タイムアウトしました。接続先と通信状態を確認してください。",
            HttpRequestException => "接続できません。URL、ネットワーク、証明書を確認してください。",
            JsonException or KeyNotFoundException => "応答形式が不正です。APIの種類とURLを確認してください。",
            InvalidOperationException => ex.Message,
            _ => $"処理できませんでした（{ex.GetType().Name}）。接続設定と入力を確認してください。"
        };
        if (!Excluded.Value)
        {
            lock (Gate) error = $"{DateTime.Now:HH:mm:ss}  {operation}\r\n{reason}";
        }
        return reason;
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request,
        string key, bool image, CancellationToken token)
    {
        int ticket = Ticket;
        var id = ticket < 0 ? "" : $"{Guid.NewGuid().ToString("N")[..6]} {request.RequestUri?.Host}";
        if (ticket >= 0)
            Record(ticket, id + " → POST", image ? "画像要求（本文非記録）" :
                await request.Content!.ReadAsStringAsync(token).ConfigureAwait(false), key);
        var response = await client.SendAsync(request, token).ConfigureAwait(false);
        try
        {
            int code = (int)response.StatusCode;
            if (ticket >= 0)
                Record(ticket, id + $" ← HTTP {code}", await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), key);
            if (response.IsSuccessStatusCode) return response;
            var hint = code switch
            {
                401 or 403 => "認証または権限エラー。APIキーとモデルの利用権限を確認してください。",
                404 => "接続先が見つかりません。API URLとモデル名を確認してください。",
                413 => "送信サイズ超過。範囲を小さくしてください。",
                429 => "利用上限または混雑。利用枠を確認し、時間を置いてください。",
                >= 500 => "接続先の障害。時間を置いて再試行してください。",
                _ => "APIの種類、モデル、入力形式を確認してください。"
            };
            throw new InvalidOperationException($"HTTP {code}  {hint}");
        }
        catch { response.Dispose(); throw; }
    }

    internal static void ShowError(Form owner)
    {
        string detail;
        lock (Gate) detail = error;
        MessageBox.Show(owner, detail.Length == 0 ? "記録されたエラーはありません。" : detail,
            "直近のAIエラー", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    internal static void ShowLog(PreviewForm owner)
    {
        using var dialog = new Form { Text = "AI通信ログ", Size = new Size(780, 500), MinimumSize = new Size(460, 300),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false };
        var body = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Dock = DockStyle.Fill, MaxLength = 0, Text = Snapshot };
        var toggle = new Button { AutoSize = true, Text = enabled ? "記録停止・消去" : "記録開始" };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.Add(toggle);
        bar.Controls.Add(new Label { AutoSize = true, Margin = new Padding(6, 9, 0, 4),
            Text = "通常タブの本文・回答をメモリに記録します。一時タブは対象外です。" });
        toggle.Click += (_, _) =>
        {
            Reset(!enabled);
            body.Clear();
            toggle.Text = enabled ? "記録停止・消去" : "記録開始";
        };
        dialog.Controls.Add(body);
        dialog.Controls.Add(bar);
        WindowAppearance.ApplyPalette(dialog, owner.DarkMode);
        dialog.ShowDialog(owner);
    }
}
