using System.Drawing.Imaging;
internal static class Shots
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory("shots");
        Clipboard.SetText("打ち合わせメモ　12月15日\r\n\r\n次回のリリースに向けて、以下の項目を確認します。\r\n\r\n・Windows 11 での起動時間\r\n・スクリーンショットの取り込みと再コピー\r\n・校正後の文章と原文の比較\r\n\r\n確認結果は金曜日までにチームへ共有してください。");
        using var form = new PreviewForm((text, prompt, token) => Task.FromResult(text.Replace("チームへ", "チームに").Replace("確認します。", "確認します。") + (prompt=="箇条書きを整理" ? " " : "\r\n")));
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(16,16);
        form.Size = new Size(980,620);
        form.Shown += async (_,_) =>
        {
            await Task.Delay(650);
            void Shot(Form f,string file)
            {
                using var bmp = new Bitmap(f.Width,f.Height);
                using var g = Graphics.FromImage(bmp);
                g.CopyFromScreen(f.Location,Point.Empty,f.Size);
                bmp.Save("shots/"+file+".png",ImageFormat.Png);
            }
            Clipboard.SetText("下書き");
            form.ImportClipboard(false);
            Clipboard.SetText("次回のリリースで確認することと担当者の一覧");
            form.ImportClipboard(false);
            TabControl? Tabs(Control root) => root as TabControl ?? root.Controls.Cast<Control>().Select(Tabs).FirstOrDefault(x => x != null);
            Tabs(form)!.SelectedIndex = 0;
            IEnumerable<Control> Desc(Control root) => root.Controls.Cast<Control>().SelectMany(x=>Desc(x).Prepend(x));
            var promptBox = Desc(Tabs(form)!.SelectedTab!).OfType<TextBox>().Single(x=>x.AccessibleName=="AIへの指示");
            void ActionNamed(string name) => Desc(form).OfType<Button>().First(x=>x.Visible && x.AccessibleName==name).PerformClick();
            foreach(var prompt in new[]{"箇条書きを整理","誤字を修正"})
            {
                promptBox.Text=prompt;
                ActionNamed("AI編集");
                await Task.Delay(400);
            }
            promptBox.Text="箇条書きの表現をそろえて、読みやすく整えて";
            ActionNamed("AI編集のバージョン");
            promptBox.Select(promptBox.TextLength,0);
            foreach (var theme in new[]{"light", "dark"})
            {
                await Task.Delay(400);
                Shot(form,"ClipAI-"+theme);
                var menu = form.MainMenuStrip!.Items.OfType<ToolStripMenuItem>().First(i => i.Text!.StartsWith("編集", StringComparison.Ordinal));
                menu.ShowDropDown();
                await Task.Delay(350);
                Shot(form,"ClipAI-edit-"+theme);
                menu.HideDropDown();
                form.BeginInvoke((Action)(async () =>
                {
                    await Task.Delay(450);
                    var dialog = Application.OpenForms.OfType<SettingsDialog>().Single();
                    Shot(dialog,"ClipAI-options-"+theme);
                    var tabs = dialog.Controls.OfType<TabControl>().Single();
                    tabs.SelectedIndex=1;
                    await Task.Delay(300);
                    Shot(dialog,"ClipAI-ai-"+theme);
                    if (theme=="light")
                    {
                        tabs.SelectedIndex=0;
                        IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(x=>All(x).Prepend(x));
                        All(dialog).OfType<CheckBox>().Single(x=>x.Text=="ダークモード").Checked=true;
                        dialog.AcceptButton!.PerformClick();
                    }
                    else dialog.Close();
                }));
                form.ShowSettings();
            }
            form.Close();
        };
        Application.Run(form);
    }
}
