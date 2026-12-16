using System.Drawing.Imaging;
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var cli = new LlmSettings { UseClaudeCode = true };
        using var dialog = new SettingsDialog(new AppSettings { Llm = cli, DarkMode = true }, () => "");
        dialog.Show();
        dialog.Controls.OfType<TabControl>().Single().SelectedIndex = 1;
        Application.DoEvents();
        Thread.Sleep(500);
        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
        using (var g = Graphics.FromImage(bitmap))
            g.CopyFromScreen(dialog.Location, Point.Empty, dialog.Size);
        bitmap.Save("Claude-settings.png", ImageFormat.Png);
        dialog.Close();
        Console.WriteLine(ClaudeCode.FindExecutable());
        var edited = PatchAgent.EditAsync("原文", "校正", cli, default).GetAwaiter().GetResult();
        if (edited != "修正") throw new Exception("patch mismatch");
        Console.WriteLine("PASS CLI patched text");
        using var stream = new MemoryStream();
        using (var image = new Bitmap(16,16)) image.Save(stream,ImageFormat.Png);
        if (ScreenshotOcr.ReadAsync(stream.ToArray(),cli,default).GetAwaiter().GetResult() != "画像") throw new Exception("image mismatch");
        Console.WriteLine("PASS CLI OCR");
        if (PatchAgent.EditAsync("原文","質問",cli,default,question:true).GetAwaiter().GetResult() != "回答") throw new Exception("question mismatch");
        Console.WriteLine("PASS CLI question");
    }
}
