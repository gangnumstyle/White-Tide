using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace LiteBrowser;

/// <summary>
/// Page translation through Google Translate's free web service (no account or key).
/// web/inject/translate.js finds the page's text and asks for it in batches; only pages you
/// choose to translate (or languages you set to "always translate") are ever sent.
/// The engine's own on-device translator (window.Translator) reports every language as
/// unavailable inside WebView2, so it can't be used.
/// </summary>
public static class Translator
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) WhiteTide");
        return http;
    }

    /// <summary>Most text one request may carry, and most pieces. The page script stays well under both.</summary>
    public const int MaxChars = 20000, MaxPieces = 200;

    /// <summary>Languages offered in Settings (Google's codes).</summary>
    public static readonly string[] Languages =
    {
        "af", "ar", "bg", "bn", "ca", "cs", "cy", "da", "de", "el", "en", "es", "et", "fa", "fi", "fil", "fr", "ga",
        "gu", "he", "hi", "hr", "hu", "hy", "id", "is", "it", "ja", "ka", "kk", "km", "kn", "ko", "lo", "lt", "lv",
        "mk", "ml", "mn", "mr", "ms", "my", "ne", "nl", "no", "pa", "pl", "pt", "ro", "ru", "si", "sk", "sl", "sq",
        "sr", "sv", "sw", "ta", "te", "th", "tr", "uk", "ur", "uz", "vi", "zh-CN", "zh-TW", "zu"
    };

    /// <summary>Your Windows display language, as a translation target.</summary>
    public static string DefaultTarget()
    {
        var ui = CultureInfo.CurrentUICulture;
        return Normalize(ui.Name.Length > 0 ? ui.Name : "en") is { Length: > 0 } c && Languages.Contains(c) ? c : "en";
    }

    /// <summary>"fr-FR" → "fr", "zh-Hant" → "zh-TW", "iw" → "he". Empty if it isn't a language code.</summary>
    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "";
        var parts = code.Trim().Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        string p = parts[0].ToLowerInvariant();
        if (p.Length < 2 || p.Length > 3 || !p.All(char.IsAsciiLetterLower) || p == "und" || p == "mul" || p == "zxx") return "";
        if (p == "zh")
        {
            string rest = string.Join('-', parts.Skip(1)).ToLowerInvariant();
            return rest.Contains("tw") || rest.Contains("hk") || rest.Contains("mo") || rest.Contains("hant") ? "zh-TW" : "zh-CN";
        }
        return p switch { "iw" => "he", "in" => "id", "ji" => "yi", "jw" => "jv", "nb" or "nn" => "no", "tl" => "fil", _ => p };
    }

    /// <summary>Same language, ignoring the country part ("en" and "en-GB"; but not zh-CN and zh-TW).</summary>
    public static bool SameLanguage(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    public static string Name(string code)
    {
        code = Normalize(code);
        if (code == "zh-CN") return "Chinese (Simplified)";
        if (code == "zh-TW") return "Chinese (Traditional)";
        if (code == "fil") return "Filipino";
        try
        {
            var c = CultureInfo.GetCultureInfo(code);
            if (!c.EnglishName.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)) return c.EnglishName;
        }
        catch { }
        return code.ToUpperInvariant();
    }

    public sealed record Result(string[] Texts, string? DetectedLanguage);

    /// <summary>
    /// Translates each piece of text. from = "auto" lets Google work out the language (and report it);
    /// short pieces guess badly, so the page script asks that only for one longer sample.
    /// </summary>
    /// <param name="html">The texts are HTML (the page script marks each piece of a paragraph with &lt;a i=N&gt;).</param>
    public static async Task<Result> TranslateAsync(string from, string to, IReadOnlyList<string> texts, bool html = false, CancellationToken ct = default)
    {
        if (texts.Count == 0) return new Result(Array.Empty<string>(), null);
        string sl = from == "auto" ? "auto" : Normalize(from);
        string tl = Normalize(to);
        if (sl.Length == 0 || tl.Length == 0) throw new ArgumentException("Unknown language.");

        var body = new StringBuilder();
        foreach (var t in texts)
        {
            if (body.Length > 0) body.Append('&');
            body.Append("q=").Append(Uri.EscapeDataString(t));
        }
        string url = "https://translate.googleapis.com/translate_a/t?client=gtx&format=" + (html ? "html" : "text") +
                     "&sl=" + Uri.EscapeDataString(sl) + "&tl=" + Uri.EscapeDataString(tl);
        using var content = new StringContent(body.ToString(), Encoding.UTF8, "application/x-www-form-urlencoded");
        using var resp = await Http.PostAsync(url, content, ct);
        if ((int)resp.StatusCode == 429) throw new HttpRequestException("Google Translate is busy, try again in a minute");
        resp.EnsureSuccessStatusCode();
        string json = await resp.Content.ReadAsStringAsync(ct);

        // Answers look like ["a","b"], or [["a","fr"],["b","fr"]] when the language was "auto".
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.String && texts.Count == 1) return new Result(new[] { root.GetString() ?? "" }, null);
        if (root.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Unexpected answer from Google Translate.");
        var outTexts = new string[texts.Count];
        string? detected = null;
        int i = 0;
        foreach (var item in root.EnumerateArray())
        {
            if (i >= outTexts.Length) break;
            if (item.ValueKind == JsonValueKind.String) outTexts[i] = item.GetString() ?? "";
            else if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0)
            {
                outTexts[i] = item[0].ValueKind == JsonValueKind.String ? item[0].GetString() ?? "" : texts[i];
                if (detected == null && item.GetArrayLength() > 1 && item[1].ValueKind == JsonValueKind.String)
                    detected = Normalize(item[1].GetString());
            }
            else outTexts[i] = texts[i];
            i++;
        }
        for (; i < outTexts.Length; i++) outTexts[i] = texts[i]; // missing answers: keep the original
        return new Result(outTexts, string.IsNullOrEmpty(detected) ? null : detected);
    }
}
