using System.Drawing.Imaging;
internal static class Shots
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory("shots");
        Clipboard.SetText("打ち合わせメモ　12月15日\r\n\r\n次回のリリースに向けて、以下の項目を確認します。\r\n\r\n・Windows 11 での起動時間\r\n・スクリーンショットの取り込みと再コピー\r\n・校正後の文章と原文の比較\r\n\r\n確認結果は金曜日までにチームへ共有してください。");
        using var form = new PreviewForm();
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
            Shot(form,"ClipAI");
            var menu = form.MainMenuStrip!.Items.OfType<ToolStripMenuItem>().First(i => i.Text!.StartsWith("編集", StringComparison.Ordinal));
            menu.ShowDropDown();
            await Task.Delay(500);
            Shot(form,"ClipAI-menu");
            menu.HideDropDown();
            form.BeginInvoke((Action)(async () =>
            {
                await Task.Delay(600);
                var dialog = Application.OpenForms.OfType<SettingsDialog>().Single();
                Shot(dialog,"ClipAI-settings");
                dialog.Close();
            }));
            form.ShowSettings();
            form.Close();
        };
        Application.Run(form);
    }
}
