internal sealed class ImageOcrConsentDialog : Form
{
    internal void ShowTarget(Bitmap target)
    {
        ClientSize = new Size(ClientSize.Width, ClientSize.Height + 180);
        Controls.Add(new PictureBox { Image = target, Dock = DockStyle.Top, Height = 180,
            SizeMode = PictureBoxSizeMode.CenterImage, AccessibleName = "送信画像の確認" });
    }

    public ImageOcrConsentDialog(Uri? endpoint, bool dark, string target = "いま開いている画像全体")
    {
        Text = "画像の送信を確認";
        ClientSize = new Size(540, 190);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;

        var message = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            Text = $"文字抽出のため、{target}を次の接続先に送ります。\n\n{endpoint?.GetLeftPart(UriPartial.Path) ?? "Claude Code（claude.exe の認証・接続先を使用）"}\n\n送信する画像に機密情報が含まれていないか確認してください。"
        };
        var send = new Button { Text = "送信して文字抽出", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange([cancel, send]);
        Controls.Add(message);
        Controls.Add(actions);
        AcceptButton = CancelButton = cancel;
        Shown += (_, _) => cancel.Focus();
        WindowAppearance.ApplyPalette(this, dark);
        Shown += (_, _) => WindowAppearance.ApplyTitleBar(this, dark);
    }
}
