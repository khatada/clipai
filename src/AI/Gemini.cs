using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

internal static class Gemini
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    }) { Timeout = TimeSpan.FromSeconds(60) };

    internal static async Task<string> SendAsync(HttpClient? client, LlmProvider provider, Uri endpoint, string key, string system,
        string input, byte[]? png, CancellationToken token)
    {
        var parts = new List<object> { new { text = input } };
        if (png is not null)
            parts.Add(new { inlineData = new { mimeType = "image/png", data = png } });

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        var custom = provider == LlmProvider.CustomGemini;
        request.Headers.Add(custom ? "api-key" : "x-goog-api-key", key);
        request.Content = JsonContent.Create(new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = new[] { new { role = "user", parts } }
        });
        RequestUsage.Current.Value?.Call(custom ? "Gemini（独自）" : "Gemini 3.8 Flash");
        using var response = await (client ?? Client).SendAsync(request, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Gemini API エラー（HTTP {(int)response.StatusCode}）。APIキーと利用上限を確認してください。");

        try
        {
            using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(token).ConfigureAwait(false);
            if (document is not null && document.RootElement.TryGetProperty("candidates", out var candidates) &&
                candidates.GetArrayLength() > 0 && candidates[0].GetProperty("finishReason").ValueEquals("STOP"))
            {
                var result = new StringBuilder();
                foreach (var part in candidates[0].GetProperty("content").GetProperty("parts").EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                    if (part.TryGetProperty("text", out var text)) result.Append(text.GetString());
                }
                var answer = result.ToString();
                if (!string.IsNullOrWhiteSpace(answer)) return answer;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException("Gemini の応答を読み取れませんでした。", ex);
        }
        throw new InvalidOperationException("Gemini の回答が空、制限対象、または途中で終了したため反映しませんでした。");
    }
}
