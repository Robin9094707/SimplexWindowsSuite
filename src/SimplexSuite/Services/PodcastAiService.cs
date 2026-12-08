using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Services;

/// <summary>API-Schlüssel der KI-Anbieter, verschlüsselt mit dem Windows-Benutzerkonto (DPAPI).</summary>
internal static class AiKeys
{
    private static string PathFor(string provider) => Path.Combine(AppPaths.DataRoot, $"ai-key-{provider}.dpapi");

    public static bool Exists(AiProvider provider) =>
        !provider.NeedsKey || (provider.Id == "openai" ? OpenAiKey.Exists : File.Exists(PathFor(provider.Id)));

    public static void Save(AiProvider provider, string key)
    {
        key = key.Trim();
        if (provider.Id == "openai") { OpenAiKey.Save(key); return; }
        if (key.Length < 12 || key.Any(char.IsWhiteSpace)) throw new ArgumentException("Füge einen gültigen API-Schlüssel ein.");
        var plain = Encoding.UTF8.GetBytes(key);
        string path = PathFor(provider.Id), temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(AppPaths.DataRoot);
            File.WriteAllBytes(temporary, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static string? Read(AiProvider provider)
    {
        if (!provider.NeedsKey) return null;
        if (provider.Id == "openai") return OpenAiKey.Require();
        if (!File.Exists(PathFor(provider.Id))) throw new InvalidOperationException($"Hinterlege zuerst unter Einstellungen → KI einen Schlüssel für {provider.Name}.");
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(PathFor(provider.Id)), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static void Delete(AiProvider provider)
    {
        if (provider.Id == "openai") OpenAiKey.Delete();
        else if (File.Exists(PathFor(provider.Id))) File.Delete(PathFor(provider.Id));
    }
}

/// <summary>
/// Optionale Sprach-KI über die OpenAI-kompatible Chat-Schnittstelle, die Gemini, Groq, Mistral, OpenRouter, Cerebras,
/// Ollama und OpenAI gleichermaßen anbieten. Nichts wird gesendet, solange kein Anbieter gewählt ist.
/// </summary>
internal static class PodcastAiService
{
    private static readonly HttpClient Cloud = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(4) };
    private static readonly HttpClient Local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>Gewählter Anbieter, sofern eingerichtet.</summary>
    public static AiProvider? Current => PodcastAi.Find(AppSettings.Current.AiProvider);

    public static bool IsReady => Current is { } provider && AiKeys.Exists(provider) && Model(provider).Length > 0;

    public static string Model(AiProvider provider) =>
        AppSettings.Current.AiModels.TryGetValue(provider.Id, out var model) && !string.IsNullOrWhiteSpace(model) ? model : provider.DefaultModel;

    /// <summary>Wie viel Transkript der Anbieter verkraftet (kostenlose Tarife haben enge Token-Limits pro Minute).</summary>
    public static int InputBudget(AiProvider provider) => provider.Id switch
    {
        "gemini" => 300_000,
        "openai" => 200_000,
        "mistral" or "openrouter" => 60_000,
        "cerebras" => 30_000,
        "groq" => 16_000,
        _ => 14_000,
    };

    public static async Task<string[]> ModelsAsync(AiProvider provider, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(provider.BaseUrl), "models"));
        Authorize(request, provider);
        using var response = await Client(provider).SendAsync(request, ct);
        await EnsureSuccessAsync(response, provider, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return PodcastAi.ReadModels(json.RootElement, provider.Id);
    }

    /// <summary>Eine Chat-Anfrage. Bei <paramref name="json"/> wird JSON-Ausgabe erbeten (mit Rückfall, falls das Modell es nicht kann).</summary>
    public static async Task<string> ChatAsync(string prompt, bool json, int maxTokens, CancellationToken ct, AiProvider? provider = null)
    {
        provider ??= Current ?? throw new InvalidOperationException("Wähle zuerst unter Einstellungen → KI einen Anbieter.");
        try { return await SendChatAsync(provider, prompt, json, maxTokens, ct); }
        catch (HttpRequestException ex) when (json && ex.StatusCode == HttpStatusCode.BadRequest)
        {
            return await SendChatAsync(provider, prompt, false, maxTokens, ct);
        }
    }

    private static async Task<string> SendChatAsync(AiProvider provider, string prompt, bool json, int maxTokens, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = Model(provider),
            ["messages"] = new object[]
            {
                new { role = "system", content = PodcastAi.SystemPrompt },
                new { role = "user", content = prompt },
            },
            ["temperature"] = 0.3,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
        };
        if (json) body["response_format"] = new { type = "json_object" };
        if (provider.Id == "openai")
        {
            body.Remove("max_tokens");
            body.Remove("temperature");
            body["max_completion_tokens"] = maxTokens;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(provider.BaseUrl), "chat/completions")) { Content = JsonContent.Create(body) };
        Authorize(request, provider);
        using var response = await Client(provider).SendAsync(request, ct);
        if (json && response.StatusCode == HttpStatusCode.BadRequest)
            throw new HttpRequestException("JSON-Ausgabe nicht unterstützt", null, HttpStatusCode.BadRequest);
        await EnsureSuccessAsync(response, provider, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var text = PodcastAi.ReadChatResponse(doc.RootElement);
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException($"{provider.Name} hat keine Antwort geliefert. Probiere ein anderes Modell.");
        return text;
    }

    /// <summary>Zusammenfassung in Markdown; lange Folgen werden gleichmäßig gekürzt übergeben.</summary>
    public static async Task<string> SummarizeAsync(IReadOnlyList<SpeakerLine> lines, IReadOnlyList<string> fallback, CancellationToken ct)
    {
        var provider = Current ?? throw new InvalidOperationException("Kein KI-Anbieter gewählt.");
        string transcript = lines.Count > 0 ? PodcastAi.Transcript(lines, InputBudget(provider)) : string.Join("\n", fallback);
        if (transcript.Length > InputBudget(provider)) transcript = transcript[..InputBudget(provider)];
        if (transcript.Trim().Length == 0) throw new InvalidOperationException("Zum Zusammenfassen ist ein Transkript erforderlich.");
        return (await ChatAsync(PodcastAi.SummaryPrompt(transcript, AppSettings.Current.SummaryHighlights), false, 2200, ct)).Trim();
    }

    private static HttpClient Client(AiProvider provider) => provider.Local ? Local : Cloud;

    private static void Authorize(HttpRequestMessage request, AiProvider provider)
    {
        if (AiKeys.Read(provider) is { } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (provider.Id == "openrouter") request.Headers.TryAddWithoutValidation("X-Title", "Podcast Studio");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, AiProvider provider, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string detail = "";
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0 ? doc.RootElement[0] : doc.RootElement;
            if (root.TryGetProperty("error", out var error))
                detail = error.ValueKind == JsonValueKind.String ? error.GetString() ?? ""
                    : error.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        if (detail.Length > 220) detail = detail[..220] + " …";
        string hint = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Der API-Schlüssel wurde abgelehnt – prüfe ihn unter Einstellungen → KI.",
            HttpStatusCode.TooManyRequests => "Das kostenlose Kontingent ist gerade ausgeschöpft. Warte eine Minute oder wähle einen anderen Anbieter.",
            HttpStatusCode.NotFound => "Das Modell gibt es bei diesem Anbieter nicht (mehr). Lade unter Einstellungen → KI die Modellliste neu.",
            HttpStatusCode.RequestEntityTooLarge => "Die Folge ist für das Limit dieses Anbieters zu lang. Gemini verkraftet die längsten Texte.",
            _ => "Prüfe die Internetverbindung und versuche es erneut.",
        };
        throw new HttpRequestException($"{provider.Name}: HTTP {(int)response.StatusCode}. {hint}" + (detail.Length > 0 ? $"\n{detail}" : ""), null, response.StatusCode);
    }
}
