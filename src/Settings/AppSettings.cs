using System.Security.Cryptography;
using System.Text;

internal enum LlmProvider { OpenAI, OpenRouter, Compatible, Gemini, CustomGemini }

internal sealed record LlmSettings(
    LlmProvider Provider = LlmProvider.OpenAI, string Url = "", string Model = "", string ApiKey = "")
{
    public bool UseClaudeCode { get; init; }
    public bool BusinessMode { get; init; }
    public string ApprovedEndpoint { get; init; } = "";

    private const string GeminiModel = "gemini-3.8-flash";
    private const string GeminiUrl = "https://generativelanguage.googleapis.com/v1beta/models/" + GeminiModel + ":generateContent";
    private const string OpenAiUrl = "https://api.openai.com/v1/responses";
    private const string OpenRouterUrl = "https://openrouter.ai/api/v1/responses";

    public string DefaultUrl => Provider switch
    {
        LlmProvider.OpenAI => OpenAiUrl,
        LlmProvider.OpenRouter => OpenRouterUrl,
        LlmProvider.Gemini => GeminiUrl,
        _ => ""
    };

    public string DefaultModel => Provider switch
    {
        LlmProvider.OpenAI => Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-6-luna",
        LlmProvider.OpenRouter => "openai/gpt-5.2",
        LlmProvider.Gemini => GeminiModel,
        _ => ""
    };

    public string ToolType => Provider == LlmProvider.OpenRouter ? "openrouter:apply_patch" : "apply_patch";

    public Uri ResolveUrl()
    {
        if (Provider == LlmProvider.Gemini) return new Uri(GeminiUrl);
        if (Provider == LlmProvider.CustomGemini)
        {
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var custom) || custom.Scheme != Uri.UriSchemeHttps ||
                custom.Host.Length == 0 || custom.UserInfo.Length != 0 || custom.Fragment.Length != 0 ||
                (custom.Query.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(custom.Query, @"^\?api-version=[a-zA-Z0-9.-]+$")))
                throw new InvalidOperationException("独自GeminiのHTTPS完全URLを入力してください。認証情報は含めず、クエリは api-version のみ使えます。");
            return custom;
        }
        if (!Uri.TryCreate(Url.Length == 0 ? DefaultUrl : Url, UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new InvalidOperationException("Responses APIのURLを入力してください。HTTPS、またはローカルのHTTPが使えます。");
        return uri;
    }

    public Uri ResolveApprovedUrl()
    {
        if (!BusinessMode) return ResolveUrl();
        if (UseClaudeCode)
            throw new InvalidOperationException("業務モードではClaude Code CLIを使用できません。");
        if (!Uri.TryCreate(ApprovedEndpoint, UriKind.Absolute, out var approved) ||
            approved.Scheme != Uri.UriSchemeHttps || approved.Host.Length == 0 ||
            approved.UserInfo.Length != 0 || approved.Fragment.Length != 0)
            throw new InvalidOperationException("業務モードで許可する社内LLMのHTTPS完全URLを入力してください。");
        var actual = ResolveUrl();
        if (actual != approved)
            throw new InvalidOperationException("業務モードに登録した接続先とAPI URLが一致しません。送信を中止しました。");
        return actual;
    }

    public string ResolveApiKey(Uri url)
    {
        if (Provider == LlmProvider.Gemini)
            return url == new Uri(GeminiUrl) ? (ApiKey.Length > 0 ? ApiKey : Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "") : "";
        if (Provider == LlmProvider.CustomGemini)
            return url == ResolveUrl() ? ApiKey : "";
        if (ApiKey.Length > 0)
            return ApiKey;

        // Environment credentials are only sent to their original provider.
        if (Provider == LlmProvider.OpenAI && url == new Uri(OpenAiUrl))
            return Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "";
        if (Provider == LlmProvider.OpenRouter && url == new Uri(OpenRouterUrl))
            return Environment.GetEnvironmentVariable("OPENROUTER_API_KEY") ?? "";
        return "";
    }

    public bool SameEndpoint(LlmSettings other)
    {
        if (Provider != other.Provider)
            return false;
        try { return ResolveUrl() == other.ResolveUrl(); }
        catch (InvalidOperationException) { return false; }
    }
}

internal sealed record AppSettings(bool DarkMode = false, bool TransparentBackground = false)
{
    public string Scheme { get; init; } = "標準";
    public string BodyFont { get; init; } = "";
    public int Points { get; init; } = 12;
    public int TabColumns { get; init; } = 4;
    public bool Wrap { get; init; } = true;
    public bool LineNumbers { get; init; } = true;
    public string Position { get; init; } = "";
    public bool HideSelectionTools { get; init; }
    public int CopyMode { get; init; }
    public const string FileName = "settings.ini";
    public LlmSettings Llm { get; init; } = new();
    public string SavedInstruction { get; init; } = "";
    public string RecentFiles { get; init; } = "";

    public static AppSettings? Load(string path)
    {
        if (!File.Exists(path))
            return null;

        var section = "";
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in File.ReadLines(path))
        {
            var line = entry.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator > 0 && !line.StartsWith(';') && !line.StartsWith('#'))
                values[section + "." + line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        var providerText = values.GetValueOrDefault("LLM.Provider", "");
        var provider = Enum.TryParse<LlmProvider>(providerText, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed : LlmProvider.OpenAI;
        var encryptedKey = values.GetValueOrDefault("LLM.ApiKeyProtected", "");
        var key = encryptedKey.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(
            Convert.FromBase64String(encryptedKey), optionalEntropy: null, DataProtectionScope.CurrentUser));

        return new AppSettings(
            bool.TryParse(values.GetValueOrDefault("Appearance.DarkMode"), out var dark) && dark,
            bool.TryParse(values.GetValueOrDefault("Appearance.TransparentBackground"), out var transparent) && transparent)
        {
            Scheme = values.GetValueOrDefault("Appearance.Scheme") is "Monokai" or "Dracula" or "Nord"
                ? values["Appearance.Scheme"] : "標準",
            BodyFont = values.GetValueOrDefault("Editing.BodyFont", ""),
            Points = int.TryParse(values.GetValueOrDefault("Editing.Points"), out var size) ? Math.Clamp(size, 7, 48) : 12,
            TabColumns = int.TryParse(values.GetValueOrDefault("Editing.TabColumns"), out var width) ? Math.Clamp(width, 1, 16) : 4,
            Wrap = !bool.TryParse(values.GetValueOrDefault("Editing.Wrap"), out var wrap) || wrap,
            LineNumbers = !bool.TryParse(values.GetValueOrDefault("Editing.LineNumbers"), out var numbers) || numbers,
            Position = values.GetValueOrDefault("Appearance.Position", ""),
            HideSelectionTools = bool.TryParse(values.GetValueOrDefault("Editing.HideSelectionTools"), out var hide) && hide,
            CopyMode = int.TryParse(values.GetValueOrDefault("Editing.CopyMode"), out var mode) && mode is >= 0 and <= 4 ? mode : 0,
            SavedInstruction = string.Join(Environment.NewLine, values.GetValueOrDefault("Editing.SavedInstruction", "")
                .Split('\n').Concat(values.Where(pair => pair.Key.StartsWith("Editing.Preset", StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Value)).Where(line => line.Length > 0)),
            RecentFiles = string.Join("\n", values.Where(pair => pair.Key.StartsWith("Files.Recent", StringComparison.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => pair.Value)
                .Where(File.Exists).Take(10)),
            Llm = new LlmSettings(provider, values.GetValueOrDefault("LLM.Url", ""),
                values.GetValueOrDefault("LLM.Model", ""), key)
            {
                UseClaudeCode = bool.TryParse(values.GetValueOrDefault("LLM.UseClaudeCode"), out var cli) && cli,
                BusinessMode = bool.TryParse(values.GetValueOrDefault("LLM.BusinessMode"), out var business) && business,
                ApprovedEndpoint = values.GetValueOrDefault("LLM.ApprovedEndpoint", "")
            }
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var key = Llm.ApiKey.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(Llm.ApiKey), optionalEntropy: null, DataProtectionScope.CurrentUser));
        var recentFiles = string.Join("\n", RecentFiles.ReplaceLineEndings("\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(10).Select((file, index) => $"Recent{index}={file.ReplaceLineEndings(" ")}"));
        var contents = $"""
            [Appearance]
            Position={Position}
            Scheme={Scheme}
            DarkMode={DarkMode.ToString().ToLowerInvariant()}
            TransparentBackground={TransparentBackground.ToString().ToLowerInvariant()}

            [LLM]
            UseClaudeCode={Llm.UseClaudeCode}
            BusinessMode={Llm.BusinessMode}
            ApprovedEndpoint={Llm.ApprovedEndpoint}
            Provider={Llm.Provider}
            Url={Llm.Url}
            Model={Llm.Model}
            ApiKeyProtected={key}

            [Files]
            {recentFiles}

            [Editing]
            BodyFont={BodyFont}
            Points={Points}
            TabColumns={TabColumns}
            Wrap={Wrap}
            LineNumbers={LineNumbers}
            CopyMode={CopyMode}
            HideSelectionTools={HideSelectionTools}
            SavedInstruction={string.Join("\n", SavedInstruction.ReplaceLineEndings("\n").Split('\n').Select((line, i) => i == 0 ? line : $"Preset{i}={line}"))}
            """;
        WorkspaceStore.WriteAtomic(path, file => file.Write(Encoding.UTF8.GetBytes(contents + "\n")));
    }
}
