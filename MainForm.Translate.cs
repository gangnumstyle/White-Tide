using System.Text.Json;

namespace LiteBrowser;

// Page translation: the toolbar button, the offer/auto-translate decision for each page,
// and passing the page script's text to Google Translate (Translator.cs).
public sealed partial class MainForm
{
    /// <summary>The language pages are translated into.</summary>
    private string TranslateTarget =>
        Translator.Normalize(S.TranslateTo) is { Length: > 0 } t && Translator.Languages.Contains(t) ? t : Translator.DefaultTarget();

    private object TranslateCommand(string action, string from, bool auto = false)
    {
        string to = TranslateTarget;
        return new
        {
            wt = "tr-cmd", action, from, to, auto,
            fromName = from.Length > 0 ? Translator.Name(from) : "",
            toName = Translator.Name(to)
        };
    }

    /// <summary>The toolbar's Translate button (and the menu item): translate, or put the original back.</summary>
    private void TranslateCurrentPage()
    {
        var tab = Current;
        if (tab == null || tab.IsHome || !tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        if (tab.IsTranslated)
        {
            tab.KeepTranslatingFrom = "";
            tab.PostTranslateCommand(new { wt = "tr-cmd", action = "restore" });
            return;
        }
        // A page that says it's already in your language may just be labelled wrongly: let Google tell.
        string from = tab.PageLanguage;
        if (from.Length > 0 && Translator.SameLanguage(from, TranslateTarget)) from = "";
        tab.PostTranslateCommand(TranslateCommand("translate", from));
    }

    private void UpdateTranslateButton(BrowserTab tab, bool web)
    {
        _btnTranslate.Enabled = web;
        _btnTranslate.IconColor = web && tab.IsTranslated ? Theme.Accent : null;
        _btnTranslate.SetTooltip(web && tab.IsTranslated ? "Show original" : "Translate this page");
    }

    // Which writing system each language uses, to spot pages whose lang attribute is wrong.
    private static string ScriptOf(string lang) => Translator.Normalize(lang) switch
    {
        "ja" => "ja",
        "ko" => "ko",
        "zh-CN" or "zh-TW" => "zh",
        "ru" or "uk" or "bg" or "sr" or "mk" or "be" or "kk" or "mn" or "ky" or "tg" => "cyrillic",
        "ar" or "fa" or "ur" or "ps" => "arabic",
        "he" or "yi" => "he",
        "th" => "th",
        "el" => "el",
        "hi" or "mr" or "ne" => "devanagari",
        _ => "latin"
    };

    public void TabTranslateMessage(BrowserTab tab, JsonElement msg)
    {
        string Str(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        bool Bool(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        switch (Str("wt"))
        {
            case "tr-page":
                OnPageLanguage(tab, Translator.Normalize(Str("lang")), Str("script"));
                break;

            case "tr-req":
                OnTranslateRequest(tab, msg);
                break;

            case "tr-state":
            {
                string from = Translator.Normalize(Str("from"));
                tab.IsTranslated = Bool("on");
                if (from.Length > 0) tab.PageLanguage = from;
                if (tab.IsTranslated && from.Length > 0) tab.KeepTranslatingFrom = from;
                else if (!tab.IsTranslated && !Bool("same")) tab.KeepTranslatingFrom = ""; // "Show original"
                if (tab == Current) SyncUi();
                break;
            }

            case "tr-choice":
            {
                string lang = Translator.Normalize(Str("lang"));
                if (lang.Length == 0) return;
                S.TranslateAlways.Remove(lang);
                S.TranslateNever.Remove(lang);
                if (Str("choice") == "always") S.TranslateAlways.Add(lang);
                else if (Str("choice") == "never") S.TranslateNever.Add(lang);
                else return;
                _store.MarkDirty("settings");
                BroadcastSoon();
                break;
            }
        }
    }

    /// <summary>A page finished loading: say nothing, offer to translate it, or translate it right away.</summary>
    private void OnPageLanguage(BrowserTab tab, string declared, string script)
    {
        string target = TranslateTarget;
        bool nonLatin = script is "ja" or "ko" or "zh" or "cyrillic" or "arabic" or "he" or "th" or "el" or "devanagari";
        string lang = declared;
        // Many sites leave lang="en" on everything: the page's own letters win when they disagree.
        if (nonLatin && (lang.Length == 0 || ScriptOf(lang) != script))
            lang = script is "ja" or "ko" or "he" or "th" or "el" ? script : ""; // others: Google tells when translating
        tab.PageLanguage = lang;

        if (lang.Length == 0)
        {
            // Not sure which language, but it's clearly not written like yours: offer, Google works out the rest.
            if (nonLatin && ScriptOf(target) != script && S.TranslateOffer)
                tab.PostTranslateCommand(TranslateCommand("offer", ""));
            return;
        }
        if (Translator.SameLanguage(lang, target)) return;
        if (S.TranslateAlways.Contains(lang) || tab.KeepTranslatingFrom == lang)
            tab.PostTranslateCommand(TranslateCommand("translate", lang, auto: true));
        else if (!S.TranslateNever.Contains(lang) && S.TranslateOffer)
            tab.PostTranslateCommand(TranslateCommand("offer", lang));
    }

    private void OnTranslateRequest(BrowserTab tab, JsonElement msg)
    {
        if (!msg.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int id)) return;
        string Str(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        void Fail(string error) => tab.PostTranslateCommand(new { wt = "tr-res", id, error });

        string from = Str("from"), to = Translator.Normalize(Str("to"));
        if (from != "auto") from = Translator.Normalize(from);
        var texts = new List<string>();
        int chars = 0;
        if (msg.TryGetProperty("texts", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var t in arr.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.String) { Fail("Bad request."); return; }
                var s = t.GetString() ?? "";
                texts.Add(s);
                chars += s.Length;
            }
        if (from.Length == 0 || to.Length == 0 || texts.Count == 0 || texts.Count > Translator.MaxPieces || chars > Translator.MaxChars)
        {
            Fail("Bad request.");
            return;
        }
        if (tab.TranslateRequestsInFlight >= 6) { Fail("Too many requests at once."); return; }
        _ = RunTranslateAsync(tab, id, from, to, texts, Str("format") == "html");
    }

    private async Task RunTranslateAsync(BrowserTab tab, int id, string from, string to, List<string> texts, bool html)
    {
        tab.TranslateRequestsInFlight++;
        try
        {
            var r = await Translator.TranslateAsync(from, to, texts, html);
            tab.PostTranslateCommand(new
            {
                wt = "tr-res", id, texts = r.Texts, lang = r.DetectedLanguage,
                langName = r.DetectedLanguage != null ? Translator.Name(r.DetectedLanguage) : null
            });
        }
        catch (Exception ex)
        {
            string error = ex switch
            {
                TaskCanceledException => "Google Translate took too long to answer.",
                HttpRequestException h when h.StatusCode == null => "Couldn't reach Google Translate. Check your internet connection.",
                HttpRequestException h => "Google Translate said no (" + (h.StatusCode is { } c ? (int)c + " " + c : h.Message) + ").",
                _ => ex.Message
            };
            CrashLog.Write($"Translate failed on {CrashLog.Site(tab.Url)}: {error}");
            tab.PostTranslateCommand(new { wt = "tr-res", id, error });
        }
        finally { tab.TranslateRequestsInFlight--; }
    }

    /// <summary>Settings page: the language list for "Translate into".</summary>
    private static object TranslateLanguageList() =>
        Translator.Languages.Select(c => new { code = c, name = Translator.Name(c) }).OrderBy(x => x.name).ToArray();

    private bool ApplyTranslateSetting(string key, JsonElement value)
    {
        List<string> Langs() => value.ValueKind != JsonValueKind.Array ? new() :
            value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => Translator.Normalize(v.GetString())).Where(c => c.Length > 0).Distinct().Take(100).ToList();
        switch (key)
        {
            case "translateOffer": S.TranslateOffer = value.ValueKind == JsonValueKind.True; return true;
            case "translateTo":
                string to = value.ValueKind == JsonValueKind.String ? Translator.Normalize(value.GetString()) : "";
                S.TranslateTo = Translator.Languages.Contains(to) ? to : "";
                return true;
            case "translateAlways": S.TranslateAlways = Langs(); return true;
            case "translateNever": S.TranslateNever = Langs(); return true;
            default: return false;
        }
    }
}
