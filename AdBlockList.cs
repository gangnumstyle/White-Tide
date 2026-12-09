namespace LiteBrowser;

/// <summary>
/// Built-in ad / tracker list. Domains are matched on the request's host (the domain itself and
/// any subdomain), so e.g. "doubleclick.net" blocks ad.doubleclick.net but never a site that merely
/// contains that text. Kept to well-known ad, tracking and session-recording services that sites
/// don't need to work.
/// </summary>
public static class AdBlockList
{
    public static readonly string[] Domains =
    [
        // Google ads / analytics
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "googletagservices.com",
        "google-analytics.com", "adservice.google.com", "2mdn.net", "pagead2.googlesyndication.com",
        // ad exchanges, SSPs, DSPs
        "adnxs.com", "adsrvr.org", "advertising.com", "amazon-adsystem.com", "criteo.com", "criteo.net",
        "rubiconproject.com", "pubmatic.com", "openx.net", "casalemedia.com", "indexww.com", "bidswitch.net",
        "sharethrough.com", "smartadserver.com", "teads.tv", "yieldmo.com", "33across.com", "lijit.com",
        "sovrn.com", "contextweb.com", "gumgum.com", "triplelift.com", "3lift.com", "media.net", "adform.net",
        "adroll.com", "serving-sys.com", "zedo.com", "adsafeprotected.com", "doubleverify.com", "moatads.com",
        "id5-sync.com", "liadm.com", "adsymptotic.com", "rlcdn.com", "agkn.com", "mathtag.com", "tapad.com",
        "crwdcntrl.net", "demdex.net", "everesttech.net", "bluekai.com", "krxd.net", "exelator.com",
        "adthrive.com", "adzerk.net", "buysellads.com", "carbonads.net", "imasdk.googleapis.com",
        "ads-twitter.com", "adsterra.com", "yieldlove.com", "connatix.com", "primis.tech", "minutemedia-prebid.com",
        "springserve.com", "spotxchange.com", "spotx.tv", "undertone.com", "kargo.com", "onetag-sys.com",
        "smaato.net", "inmobi.com", "unrulymedia.com", "33across.com", "omnitagjs.com", "ay.delivery",
        "btloader.com", "confiant-integrations.net", "cootlogix.com", "ads.pubmatic.com",
        // content-recommendation ad widgets
        "taboola.com", "outbrain.com", "revcontent.com", "mgid.com", "zergnet.com", "adblade.com", "nativo.com",
        // pop-ups / aggressive ad networks
        "popads.net", "propellerads.com", "popcash.net", "exoclick.com", "juicyads.com", "trafficjunky.net",
        "hilltopads.net", "clickadu.com", "adcash.com", "admaven.com",
        // analytics, tracking pixels, session recording
        "scorecardresearch.com", "quantserve.com", "quantcount.com", "chartbeat.com", "chartbeat.net",
        "hotjar.com", "hotjar.io", "mouseflow.com", "fullstory.com", "crazyegg.com", "clarity.ms",
        "nr-data.net", "bounceexchange.com", "bouncex.net", "parsely.com", "parse.ly", "bat.bing.com",
        "analytics.twitter.com", "analytics.tiktok.com", "ct.pinterest.com", "sc-static.net",
        "px.ads.linkedin.com", "mc.yandex.ru", "sentry-cdn.com", "omtrdc.net", "2o7.net", "kochava.com",
        "branch.io", "adjust.com", "appsflyer.com", "permutive.com", "permutive.app", "cxense.com",
        "tiqcdn.com", "ensighten.com", "brightcove.net/analytics",
    ];

    /// <summary>Ad / tracking paths on hosts that are otherwise needed (matched as text in the address).</summary>
    public static readonly string[] PathMarkers =
    [
        "googletagmanager.com/gtm.js", "googletagmanager.com/gtag/js", "connect.facebook.net/en_us/fbevents",
        "facebook.com/tr?", "facebook.com/tr/", "/pagead/", "/adserver", "amazon.com/gp/aw/ads",
        "/prebid", "prebid.js",
    ];

    private static readonly HashSet<string> DomainSet = new(
        Domains.Where(d => !d.Contains('/')), StringComparer.OrdinalIgnoreCase);

    // a few entries above are host+path; treat them as path markers
    private static readonly string[] HostPathMarkers = Domains.Where(d => d.Contains('/')).ToArray();

    /// <summary>Request filter patterns for WebView2 (only matching requests reach the app).</summary>
    public static IEnumerable<string> FilterPatterns()
    {
        foreach (var d in DomainSet) yield return "*" + d + "/*";
        foreach (var m in PathMarkers.Concat(HostPathMarkers)) yield return "*" + m + "*";
    }

    public static bool IsBlocked(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        // host or any parent domain on the list
        var host = uri.Host;
        while (true)
        {
            if (DomainSet.Contains(host)) return true;
            int dot = host.IndexOf('.');
            if (dot < 0 || dot == host.Length - 1) break;
            host = host[(dot + 1)..];
            if (!host.Contains('.')) break; // stop at the TLD
        }
        var lower = url.ToLowerInvariant();
        foreach (var m in PathMarkers) if (lower.Contains(m)) return true;
        foreach (var m in HostPathMarkers) if (lower.Contains(m)) return true;
        return false;
    }
}
