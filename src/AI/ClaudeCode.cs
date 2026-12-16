using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

internal static class ClaudeCode
{
    internal static Task<string> EditAsync(string original, string instruction, bool question, CancellationToken token) =>
        DirectEdit.EditAsync(original, instruction, question, (system, input) => RunAsync(system, input, null, token));

    internal static async Task<string> OcrAsync(byte[] png, string prompt, CancellationToken token)
    {
        var answer = await RunAsync(prompt + " If blank, return exactly NO_TEXT.", "Transcribe this image.", png, token)
            .ConfigureAwait(false);
        return answer.Trim() == "NO_TEXT" ? "" : answer;
    }

    internal static string FindExecutable()
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        foreach (var entry in paths.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin")))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            var file = Path.Combine(directory, "claude.exe");
            if (File.Exists(file)) return file;
        }
        throw new InvalidOperationException("Claude Code の claude.exe が見つかりません。PATH を確認し、ClipAI を再起動してください。");
    }

    private static Task<string> RunAsync(string system, string payload, byte[]? png, CancellationToken token)
    {
        RequestUsage.Current.Value?.Call("Claude Code");
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(FindExecutable())
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetTempPath()
            };
            foreach (var arg in new[] { "-p", "--safe-mode", "--tools", "", "--strict-mcp-config",
                "--disable-slash-commands", "--no-session-persistence", "--system-prompt", system,
                "--input-format", "stream-json", "--output-format", "stream-json", "--verbose" })
                start.ArgumentList.Add(arg);
            start.Environment.Remove("OPENAI_API_KEY");
            start.Environment.Remove("OPENROUTER_API_KEY");
            using var process = new Process { StartInfo = start };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var ct = timeout.Token;
            try
            {
                var content = new List<object>();
                if (png is not null)
                    content.Add(new { type = "image", source = new { type = "base64", media_type = "image/png", data = png } });
                content.Add(new { type = "text", text = payload });
                var line = JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content } });
                ct.ThrowIfCancellationRequested();
                process.Start();
                using var stop = ct.Register(() =>
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
                });
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
                var ticket = AiTrace.Ticket;
                AiTrace.Record(ticket, "Claude → stdin", png is null ? line : "画像要求（本文非記録）");
                var output = ReadResultAsync(process.StandardOutput, ticket, ct);
                await process.StandardInput.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
                process.StandardInput.Close();
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                var result = await output.ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(result)) return result;
                throw new InvalidOperationException("Claude Code が正常に応答しませんでした。最新版と claude auth status を確認してください。");
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Claude Code がタイムアウトしました。");
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or JsonException)
            {
                throw new InvalidOperationException("Claude Code を実行できませんでした。claude --version と認証状態を確認してください。");
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
            }
        }, token);
    }

    private static async Task<string?> ReadResultAsync(StreamReader reader, int ticket, CancellationToken token)
    {
        string? result = null;
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var record = JsonDocument.Parse(line);
                var root = record.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var kind) ||
                    kind.ValueKind != JsonValueKind.String || !kind.ValueEquals("result")) continue;
                AiTrace.Record(ticket, "Claude ← result", line);
                result = root.TryGetProperty("subtype", out var status) && status.ValueKind == JsonValueKind.String && status.ValueEquals("success") &&
                    root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.False &&
                    root.TryGetProperty("result", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;
            }
            catch (JsonException) { /* Ignore non-protocol diagnostics. */ }
        }
        return result;
    }
}
